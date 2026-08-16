using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NexusFolio.Models;
using NexusFolio.Services;

namespace NexusFolio;

public partial class MainWindow : Window
{
    /// <summary>Refresh interval for portfolio, alerts and favorites. These are always live.</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);

    /// <summary>How many passes between market list refreshes (2 → 20 seconds).</summary>
    private const int MarketRefreshEveryNTicks = 2;

    /// <summary>
    /// How many symbols to fetch from the market list per pass. The catalog holds close
    /// to a thousand assets, so fetching them all every pass is not viable (batches of
    /// 20 → dozens of requests → HTTP 429). Instead the list is walked in order and
    /// covered over successive passes; filtering or searching narrows it to one pass.
    /// </summary>
    private const int MarketSymbolsPerTick = 60;

    /// <summary>Safety cap on the total number of symbols requested in one pass.</summary>
    private const int MaxSymbolsPerRefresh = 120;

    private const string AllCategories = "All Categories";

    private readonly DatabaseService _databaseService;
    private readonly MarketDataService _marketDataService;
    private readonly AssetCatalogService _catalogService;
    private readonly PortfolioHistoryService _historyService;
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _statusTimer;

    /// <summary>The window of history the chart is drawing.</summary>
    private IReadOnlyList<HistoryPoint> _history = Array.Empty<HistoryPoint>();

    /// <summary>
    /// A full year of history, whatever the chart is showing.
    ///
    /// The period breakdown needs a year of readings to answer "how did the last six
    /// months go", and fetching a separate series per chart range would both double
    /// the requests and leave the longer periods blank whenever 1M was selected. One
    /// year is fetched once and the chart draws a slice of it.
    /// </summary>
    private IReadOnlyList<HistoryPoint> _fullHistory = Array.Empty<HistoryPoint>();

    private HistoryRange _historyRange = HistoryRange.OneYear;

    /// <summary>Guards against a slow history response landing after the range changed.</summary>
    private int _historyRequestId;

    // Stops passes from overlapping; only read and written on the UI thread.
    private bool _isRefreshing;
    private bool _alarmDialogOpen;

    /// <summary>Set when a refresh pass throws locally (database trouble, not the network).</summary>
    private string? _refreshError;

    private int _tickCounter;
    private int _marketCursor;
    private int _matchCount;

    private string _searchQuery = string.Empty;
    private string _selectedCategory = AllCategories;
    private bool _favoritesOnly;

    /// <summary>Every asset in the catalog (unfiltered).</summary>
    private readonly List<MarketItem> _allMarketAssets;

    /// <summary>Assets shown on screen after filtering.</summary>
    public ObservableCollection<MarketItem> MarketItems { get; set; } = new();
    public ObservableCollection<PortfolioItem> PortfolioItems { get; set; } = new();
    public ObservableCollection<AlarmItem> Alarms { get; set; } = new();

    /// <summary>Closed trades. Their profit is banked and no longer moves with prices.</summary>
    public ObservableCollection<SaleItem> Sales { get; set; } = new();

    /// <summary>How each part of the portfolio is doing — crypto against gold, and so on.</summary>
    public ObservableCollection<CategoryPerformance> Categories { get; set; } = new();

    /// <summary>Earnings over today, this week, this month and so on — deposits excluded.</summary>
    public ObservableCollection<PeriodReturn> Periods { get; set; } = new();

    /// <summary>Money paid into the portfolio and taken back out of it. Never profit.</summary>
    public ObservableCollection<CashFlow> CashFlows { get; set; } = new();

    /// <summary>
    /// One group per symbol, reused across refreshes. The same instance has to come
    /// back every time or the grouped table would collapse and redraw on every tick.
    /// </summary>
    private readonly Dictionary<string, PositionGroup> _groupBySymbol = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Symbol → catalog category, for the category breakdown.</summary>
    private readonly Dictionary<string, string> _categoryBySymbol = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The portfolio table, grouped by asset so several purchases read as one position.
    /// Named GroupedPortfolio rather than PortfolioView because the latter is already
    /// the x:Name of the Portfolio screen itself.
    /// </summary>
    public ICollectionView? GroupedPortfolio { get; private set; }

    /// <summary>Source for the allocation bar and the value list underneath it.</summary>
    public ObservableCollection<AllocationSlice> AllocationSlices { get; set; } = new();

    /// <summary>Symbol → color slot. Color is bound to the asset, not to its rank by value.</summary>
    private readonly Dictionary<string, int> _slotBySymbol = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        _databaseService = new DatabaseService();
        _marketDataService = new MarketDataService();
        _catalogService = new AssetCatalogService();
        _historyService = new PortfolioHistoryService();
        _historyService.RegisterDerivedSymbols(_catalogService.DerivedSymbols);

        // Several purchases of one asset appear under a single summary row, which the
        // detail can be expanded from. Grouping on the shared PositionGroup instance
        // keeps the groups stable across refreshes.
        GroupedPortfolio = CollectionViewSource.GetDefaultView(PortfolioItems);
        GroupedPortfolio.GroupDescriptions.Add(new PropertyGroupDescription(nameof(PortfolioItem.Group)));

        _allMarketAssets = _catalogService.CreateMarketItems();

        foreach (var definition in _catalogService.Definitions)
            _categoryBySymbol[definition.Symbol] = definition.Category;
        _marketDataService.RegisterNativeQuoteSymbols(_catalogService.NativeQuoteSymbols);
        _marketDataService.RegisterDerivedSymbols(_catalogService.DerivedSymbols);

        _refreshTimer = new DispatcherTimer { Interval = RefreshInterval };
        _refreshTimer.Tick += async (s, e) => await OnRefreshTickAsync();

        // The data age ("3s ago") ticks every second without making a network request.
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick += (s, e) => UpdateStatusBar();

        PricesGrid.ItemsSource = MarketItems;
        // The portfolio grid binds to PortfolioView in XAML — the grouped view of the
        // same collection — so it is deliberately not assigned here.
        PortfolioDataGrid.ItemsSource = GroupedPortfolio;
        AlarmsGrid.ItemsSource = Alarms;
        CategoryList.ItemsSource = Categories;
        AllocationLegend.ItemsSource = AllocationSlices;
        Loaded += MainWindow_Loaded;
        Closed += (s, e) => { _refreshTimer.Stop(); _statusTimer.Stop(); };
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _databaseService.InitializeDatabase();
        LoadFavorites();
        InitializeCategoryFilter();
        ApplyFilter();

        await RefreshAsync(includeMarketList: true);

        _refreshTimer.Start();
        _statusTimer.Start();
    }

    private void InitializeCategoryFilter()
    {
        CategoryFilter.Items.Add(AllCategories);
        foreach (var category in _catalogService.Categories) CategoryFilter.Items.Add(category);
        CategoryFilter.SelectedIndex = 0;
    }

    private void LoadFavorites()
    {
        var favs = _databaseService.GetFavorites().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _allMarketAssets)
        {
            item.IsFavorite = favs.Contains(item.Symbol);
        }
    }

    // --- Filtreleme -------------------------------------------------------

    /// <summary>Builds the visible list from the search box and the selected category.</summary>
    private void ApplyFilter()
    {
        IEnumerable<MarketItem> query = _allMarketAssets;

        if (_favoritesOnly) query = query.Where(x => x.IsFavorite);

        if (!string.Equals(_selectedCategory, AllCategories, StringComparison.Ordinal))
            query = query.Where(x => string.Equals(x.Category, _selectedCategory, StringComparison.Ordinal));

        var needle = AssetSearch.Normalize(_searchQuery);
        if (needle.Length > 0)
            query = query.Where(x => AssetSearch.Matches(x.SearchText, needle));

        var matched = query
            .OrderByDescending(x => x.IsFavorite) // Favorites on top
            .ThenBy(x => x.Category, StringComparer.CurrentCulture)
            .ThenBy(x => x.Name, StringComparer.CurrentCulture)
            .ToList();

        _matchCount = matched.Count;
        _marketCursor = 0; // Start fetching prices from the beginning of the new list

        MarketItems.Clear();
        foreach (var item in matched) MarketItems.Add(item);

        MarketsEmptyText.Visibility = matched.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PricesGrid.Visibility = matched.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        UpdateResultCount();
    }

    private void UpdateResultCount()
    {
        var scope = _matchCount == _allMarketAssets.Count
            ? $"Listing {_allMarketAssets.Count} assets"
            : $"{_matchCount} results out of {_allMarketAssets.Count} assets";

        // In a long list prices fill in gradually; that is why some rows look empty at first.
        if (_matchCount > MarketSymbolsPerTick)
        {
            var seconds = (int)Math.Ceiling((double)_matchCount / MarketSymbolsPerTick)
                          * MarketRefreshEveryNTicks * (int)RefreshInterval.TotalSeconds;
            scope += $"  ·  prices refresh in rotation (full pass ~{seconds}s) — narrow it with a search to get them instantly";
        }

        ResultCountText.Text = scope;
    }


    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchQuery = SearchBox.Text;
        ApplyFilter();
    }

    private void CategoryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedCategory = CategoryFilter.SelectedItem as string ?? AllCategories;
        ApplyFilter();
    }

    private void FavoritesOnly_Changed(object sender, RoutedEventArgs e)
    {
        _favoritesOnly = FavoritesOnlyToggle.IsChecked == true;
        ApplyFilter();
    }

    // --- Yenileme ---------------------------------------------------------

    private async Task OnRefreshTickAsync()
    {
        _tickCounter++;

        // The market list only refreshes while the Prices tab is open, and only every few passes.
        var includeMarketList = PricesView.Visibility == Visibility.Visible
                                && _tickCounter % MarketRefreshEveryNTicks == 0;

        await RefreshAsync(includeMarketList: includeMarketList);
    }

    /// <summary>
    /// A single refresh pass. Symbols are prioritised to keep the request load down:
    /// portfolio, alerts and favorites every pass; the wide market list in rotation and
    /// only while it is on screen.
    /// </summary>
    /// <param name="force">Ignores the post-failure backoff, for manual refreshes.</param>
    /// <param name="includeMarketList">Whether to pull symbols from the market list as well.</param>
    private async Task RefreshAsync(bool force = false, bool includeMarketList = false)
    {
        // Do not start a new pass while the previous one is still running (slow network).
        if (_isRefreshing) return;
        _isRefreshing = true;

        try
        {
            SyncPortfolioFromDatabase();
            SyncAlarmsFromDatabase();
            SyncSalesFromDatabase();

            var symbols = CollectSymbolsToRefresh(includeMarketList);
            await _marketDataService.RefreshAsync(symbols, force);

            // Control returns to the UI thread after await; no Dispatcher.Invoke needed.
            ApplyPrices();
            RefreshGroupsAndCategories();
            UpdateSummary();
            UpdateAllocation();
            _refreshError = null;
            UpdateStatusBar();
            CheckAlarms();
        }
        catch (Exception ex)
        {
            // This runs off a timer through an async void handler, so an escaping
            // exception closes the app outright. The market service already contains
            // its own failures; what reaches here is the database — a locked file or
            // a full disk. A stale screen and a warning beat a window that vanishes.
            _refreshError = $"Could not read the portfolio: {ex.Message}";
            UpdateStatusBar();
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    /// <summary>Collects the symbols to price this pass, in priority order.</summary>
    private List<string> CollectSymbolsToRefresh(bool includeMarketList)
    {
        var symbols = new List<string>();

        // Priority 1: the symbols the user's money is in, and the ones they are waiting on.
        // Hand-priced rows are left out on purpose: the data source has no quote for
        // them, and asking anyway risks matching an unrelated instrument with the
        // same ticker (TTE is a Turkish fund code and also TotalEnergies).
        symbols.AddRange(PortfolioItems.Where(p => !p.IsManualPrice).Select(p => p.Symbol));
        symbols.AddRange(Alarms.Where(a => !a.IsTriggered).Select(a => a.Symbol));
        symbols.AddRange(_allMarketAssets.Where(a => a.IsFavorite).Select(a => a.Symbol));

        // The lira rate is always fetched, not only when a lira-denominated asset is
        // held. The sidebar shows it, and the sell dialog needs it to accept proceeds
        // in lira — which is exactly what a gold sale pays out in. A portfolio of only
        // dollar-quoted assets would otherwise never look it up, and selling in lira
        // would be silently unavailable.
        symbols.Add("TRY=X");

        // Priority 2: the market list on screen — a slice of it in rotation, not all of it.
        if (includeMarketList && MarketItems.Count > 0)
        {
            var visible = MarketItems.Select(m => m.Symbol).ToList();

            if (visible.Count <= MarketSymbolsPerTick)
            {
                symbols.AddRange(visible);
            }
            else
            {
                if (_marketCursor >= visible.Count) _marketCursor = 0;

                for (var i = 0; i < MarketSymbolsPerTick; i++)
                    symbols.Add(visible[(_marketCursor + i) % visible.Count]);

                _marketCursor = (_marketCursor + MarketSymbolsPerTick) % visible.Count;
            }
        }

        return symbols
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxSymbolsPerRefresh)
            .ToList();
    }

    /// <summary>Syncs the portfolio from the database without rebuilding the row objects.</summary>
    private void SyncPortfolioFromDatabase()
    {
        var dbPortfolio = _databaseService.GetPortfolio();

        var toRemove = PortfolioItems.Where(p => dbPortfolio.All(db => db.Id != p.Id)).ToList();
        foreach (var item in toRemove) PortfolioItems.Remove(item);

        foreach (var dbItem in dbPortfolio)
        {
            dbItem.Group = GroupFor(dbItem.Symbol);
            var existing = PortfolioItems.FirstOrDefault(p => p.Id == dbItem.Id);
            if (existing == null)
            {
                PortfolioItems.Add(dbItem);
            }
            else
            {
                // Every editable field is copied across, not just the numeric ones.
                // Name and purchase date were missing here: editing them wrote to the
                // database correctly but the row on screen kept the old value until
                // restart — and the group header, which rebuilds wholesale, showed the
                // new name next to a detail row still showing the old one.
                existing.CompanyName = dbItem.CompanyName;
                existing.PurchaseDate = dbItem.PurchaseDate;
                existing.Quantity = dbItem.Quantity;
                existing.AveragePrice = dbItem.AveragePrice;
                existing.DividendIncome = dbItem.DividendIncome;
                existing.IsManualPrice = dbItem.IsManualPrice;
                existing.ManualPrice = dbItem.ManualPrice;
            }
        }
    }

    /// <summary>
    /// The group for a symbol, created once and reused. Returning a fresh instance
    /// each refresh would make the grouped table collapse and redraw every tick.
    /// </summary>
    private PositionGroup GroupFor(string symbol)
    {
        if (!_groupBySymbol.TryGetValue(symbol, out var group))
        {
            group = new PositionGroup(symbol);
            _groupBySymbol[symbol] = group;
        }
        return group;
    }

    /// <summary>Recomputes each asset's combined totals and the per-category breakdown.</summary>
    private void RefreshGroupsAndCategories()
    {
        // A symbol sold out of the portfolio entirely leaves a group behind with
        // nothing to refresh from. Nothing displays it — the table groups on the rows
        // themselves — so it is dropped rather than kept holding its last totals.
        foreach (var (symbol, group) in _groupBySymbol.ToList())
        {
            var lots = PortfolioItems
                .Where(p => string.Equals(p.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (lots.Count > 0) group.Refresh(lots);
            else _groupBySymbol.Remove(symbol);
        }

        var breakdown = CategoryPerformance.Build(PortfolioItems, _categoryBySymbol);

        Categories.Clear();
        foreach (var row in breakdown) Categories.Add(row);

        CategoryEmptyText.Visibility = breakdown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var noPositions = PortfolioItems.Count == 0;
        PortfolioEmptyText.Visibility = noPositions ? Visibility.Visible : Visibility.Collapsed;
        PortfolioDataGrid.Visibility = noPositions ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Reloads closed trades. Unlike open positions these never move, so the list is
    /// simply rebuilt when its contents change.
    /// </summary>
    private void SyncSalesFromDatabase()
    {
        var dbSales = _databaseService.GetSales();

        if (dbSales.Count == Sales.Count && dbSales.All(db => Sales.Any(s => s.Id == db.Id))) return;

        Sales.Clear();
        foreach (var sale in dbSales) Sales.Add(sale);

        UpdateRealizedSummary();
    }

    /// <summary>Totals what has actually been banked, as opposed to what is still on paper.</summary>
    private void UpdateRealizedSummary()
    {
        var realized = Sales.Sum(s => s.RealizedProfitLoss);

        RealizedProfitLossText.Text = realized >= 0
            ? $"+ $ {realized:N2}"
            : $"- $ {Math.Abs(realized):N2}";
        RealizedProfitLossText.Foreground = Brush(realized >= 0 ? "#10B981" : "#EF4444");

        RealizedCountText.Text = Sales.Count switch
        {
            0 => "No sales recorded yet",
            1 => "From 1 sale",
            _ => $"From {Sales.Count} sales"
        };

        SalesEmptyText.Visibility = Sales.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncAlarmsFromDatabase()
    {
        var dbAlarms = _databaseService.GetAlarms();

        var toRemove = Alarms.Where(a => dbAlarms.All(db => db.Id != a.Id)).ToList();
        foreach (var alarm in toRemove) Alarms.Remove(alarm);

        foreach (var dbAlarm in dbAlarms)
        {
            var existing = Alarms.FirstOrDefault(a => a.Id == dbAlarm.Id);
            if (existing == null)
            {
                Alarms.Add(dbAlarm);
            }
            else
            {
                existing.TargetPrice = dbAlarm.TargetPrice;
                existing.IsTriggered = dbAlarm.IsTriggered;
            }
        }

        // The grid goes with it: a header row floating over empty space reads as a
        // screen that failed to load rather than one with nothing in it yet.
        var isEmpty = Alarms.Count == 0;
        AlarmsEmptyText.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        AlarmsGrid.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Distributes cached prices to every object on screen.</summary>
    private void ApplyPrices()
    {
        foreach (var item in _allMarketAssets)
        {
            var quote = _marketDataService.GetQuote(item.Symbol);
            if (quote == null || quote.Price <= 0) continue;

            item.CurrentPrice = quote.Price;
            item.PreviousClose = quote.PreviousClose;
        }

        // Whether the service has ever completed a pass. Before that, a missing
        // quote means "not fetched yet" and must not be reported as a problem —
        // otherwise every row wears a warning for the first ten seconds.
        var hasFetched = _marketDataService.LastSuccessfulUpdate != DateTime.MinValue;

        foreach (var item in PortfolioItems)
        {
            if (item.IsManualPrice)
            {
                // No quote exists for these. PreviousClose stays 0 so the 24h column
                // shows "-" rather than implying a movement nobody measured.
                item.CurrentPrice = item.ManualPrice;
                item.PreviousClose = 0m;
                item.IsPriceUnavailable = false;
                continue;
            }

            var quote = _marketDataService.GetQuote(item.Symbol);
            if (quote == null || quote.Price <= 0)
            {
                // Every portfolio symbol goes into each request, so once a pass has
                // succeeded a still-missing quote means the source does not carry
                // this symbol — not that its turn has not come round yet.
                item.IsPriceUnavailable = hasFetched;
                continue;
            }

            item.CurrentPrice = quote.Price;
            item.PreviousClose = quote.PreviousClose;
            item.IsPriceUnavailable = false;
        }

        foreach (var alarm in Alarms)
        {
            if (_marketDataService.TryGetPrice(alarm.Symbol, out var price)) alarm.CurrentPrice = price;
        }
    }

    private void UpdateSummary()
    {
        decimal totalCost = 0;
        decimal totalValue = 0;
        decimal totalDividend = 0;
        decimal previousValue = 0;

        // Holdings the data source cannot price are counted separately rather than
        // folded in at a value of zero. Folding them in reported their entire cost
        // as a loss and pulled the headline percentage down with it — a number that
        // looked like a market move but only meant "symbol not found".
        var unpricedCount = 0;
        decimal unpricedCost = 0;

        foreach (var item in PortfolioItems)
        {
            if (!item.HasPrice)
            {
                unpricedCount++;
                unpricedCost += item.AveragePrice * item.Quantity;
                continue;
            }

            totalCost += item.AveragePrice * item.Quantity;
            totalValue += item.CurrentPrice * item.Quantity;
            totalDividend += item.DividendIncome;

            // When the previous close is unknown, the current price is used so the daily change is not skewed.
            previousValue += (item.PreviousClose > 0 ? item.PreviousClose : item.CurrentPrice) * item.Quantity;
        }

        UpdatePriceWarning(unpricedCount, unpricedCost);

        var totalProfitLoss = (totalValue - totalCost) + totalDividend;
        var totalProfitLossPercentage = totalCost > 0 ? (totalProfitLoss / totalCost) * 100 : 0;

        // What the whole exercise has actually produced: gains still on paper, gains
        // already banked, and dividends collected. Each was shown separately before,
        // and the one number that answers "am I ahead" existed nowhere.
        var realized = Sales.Sum(s => s.RealizedProfitLoss);
        var totalReturn = totalProfitLoss + realized;

        TotalReturnText.Text = totalReturn >= 0 ? $"+ $ {totalReturn:N2}" : $"- $ {Math.Abs(totalReturn):N2}";
        TotalReturnText.Foreground = Brush(totalReturn >= 0 ? "#10B981" : "#EF4444");
        TotalReturnBreakdownText.Text =
            $"open {totalProfitLoss:+0.00;-0.00;0.00}  ·  realized {realized:+0.00;-0.00;0.00}" +
            (totalDividend > 0 ? $"  ·  dividends +{totalDividend:N2}" : string.Empty);

        TotalBalanceText.Text = $"$ {totalValue:N2}";

        TotalProfitLossText.Text = totalProfitLoss >= 0 ? $"+ $ {totalProfitLoss:N2}" : $"- $ {Math.Abs(totalProfitLoss):N2}";
        TotalProfitLossText.Foreground = Brush(totalProfitLoss >= 0 ? "#10B981" : "#EF4444");

        TotalProfitLossPercentageText.Text = $"{totalProfitLossPercentage:+0.00;-0.00;0.00}%";
        TotalProfitLossPercentageText.Foreground = Brush(totalProfitLossPercentage >= 0 ? "#34D399" : "#F87171");

        var dailyChange = totalValue - previousValue;
        var dailyChangePercentage = previousValue > 0 ? (dailyChange / previousValue) * 100 : 0;

        DailyChangeText.Text = previousValue > 0
            ? $"Today: {(dailyChange >= 0 ? "+" : "-")}$ {Math.Abs(dailyChange):N2}  ({dailyChangePercentage:+0.00;-0.00;0.00}%)"
            : "Today: -";
        DailyChangeText.Foreground = Brush(dailyChange >= 0 ? "#34D399" : "#F87171");

        // The same balance in lira. Everything is stored and computed in dollars, but
        // the money was spent in lira and that is the figure that means something day
        // to day. Blank rather than zero when the rate has not arrived — a balance of
        // "₺ 0.00" would be read as a balance, not as a missing exchange rate.
        var rate = _marketDataService.UsdTryRate;
        TotalBalanceTryText.Text = rate > 0 ? $"≈ ₺ {totalValue * rate:N2}" : string.Empty;

        UpdateMoneyLedger();
        UpdatePeriodBreakdown();
        UpdateHistorySummary();
    }

    /// <summary>
    /// Updates the asset allocation: stacked ratio bar plus value list.
    ///
    /// The top 5 assets are shown individually and the rest fold into "Other" — both
    /// because the verified palette only has 5 slots, and because beyond 6 slices
    /// neighbouring slices start blending into each other.
    /// </summary>
    private void UpdateAllocation()
    {
        var totals = PortfolioItems
            .Where(p => p.Quantity * p.CurrentPrice > 0)
            .GroupBy(p => p.Symbol, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                Symbol = g.Key,
                Name = g.First().CompanyName,
                Value = g.Sum(p => p.Quantity * p.CurrentPrice)
            })
            .OrderByDescending(x => x.Value)
            .ToList();

        var grandTotal = totals.Sum(x => x.Value);
        AllocationTotalText.Text = $"$ {grandTotal:N2}";

        var isEmpty = totals.Count == 0 || grandTotal <= 0;
        AllocationEmptyText.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        AllocationBar.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;

        if (isEmpty)
        {
            AllocationSlices.Clear();
            AllocationBar.ColumnDefinitions.Clear();
            AllocationBar.Children.Clear();
            _slotBySymbol.Clear();
            return;
        }

        var named = totals.Take(ChartPalette.MaxNamedSlices).ToList();
        var rest = totals.Skip(ChartPalette.MaxNamedSlices).ToList();

        AssignColorSlots(named.Select(x => x.Symbol).ToList());

        // Draw order = slot order. Reordering by value would break the verified
        // "adjacent pair" color separation.
        var ordered = named
            .OrderBy(x => _slotBySymbol.TryGetValue(x.Symbol, out var slot) ? slot : int.MaxValue)
            .Select(x => new AllocationSlice
            {
                Symbol = x.Symbol,
                ColorHex = ChartPalette.Categorical[_slotBySymbol[x.Symbol]],
                Name = string.IsNullOrWhiteSpace(x.Name) ? x.Symbol : x.Name,
                Value = x.Value,
                Share = (double)(x.Value / grandTotal) * 100
            })
            .ToList();

        if (rest.Count > 0)
        {
            var restValue = rest.Sum(x => x.Value);
            ordered.Add(new AllocationSlice
            {
                Symbol = "Other",
                ColorHex = ChartPalette.Other,
                Name = $"{rest.Count} assets",
                Value = restValue,
                Share = (double)(restValue / grandTotal) * 100
            });
        }

        SyncAllocationSlices(ordered);
        RebuildAllocationBar();
    }

    /// <summary>
    /// Assigns a persistent color slot to each symbol. Color follows the asset, not the
    /// position: an asset keeps its color when price moves reshuffle the slices.
    /// </summary>
    private void AssignColorSlots(List<string> symbols)
    {
        // Release slots held by symbols that are no longer visible.
        foreach (var gone in _slotBySymbol.Keys.Where(s => !symbols.Contains(s, StringComparer.OrdinalIgnoreCase)).ToList())
            _slotBySymbol.Remove(gone);

        foreach (var symbol in symbols)
        {
            if (_slotBySymbol.ContainsKey(symbol)) continue;

            var used = _slotBySymbol.Values.ToHashSet();
            var free = Enumerable.Range(0, ChartPalette.Categorical.Length).FirstOrDefault(i => !used.Contains(i), -1);
            if (free >= 0) _slotBySymbol[symbol] = free;
        }
    }

    /// <summary>Updates list rows in place instead of rebuilding them and causing flicker.</summary>
    private void SyncAllocationSlices(List<AllocationSlice> desired)
    {
        var sameShape = desired.Count == AllocationSlices.Count &&
                        desired.Zip(AllocationSlices).All(pair =>
                            string.Equals(pair.First.Symbol, pair.Second.Symbol, StringComparison.OrdinalIgnoreCase));

        if (!sameShape)
        {
            AllocationSlices.Clear();
            foreach (var slice in desired) AllocationSlices.Add(slice);
            return;
        }

        for (var i = 0; i < desired.Count; i++)
        {
            AllocationSlices[i].Name = desired[i].Name;
            AllocationSlices[i].Value = desired[i].Value;
            AllocationSlices[i].Share = desired[i].Share;
        }
    }

    /// <summary>
    /// Builds the ratio bar. When the slice count is unchanged only the column widths are
    /// updated, so the bar is not redrawn and does not flicker every pass.
    /// </summary>
    private void RebuildAllocationBar()
    {
        var count = AllocationSlices.Count;

        if (AllocationBar.ColumnDefinitions.Count != count)
        {
            AllocationBar.ColumnDefinitions.Clear();
            AllocationBar.Children.Clear();

            for (var i = 0; i < count; i++)
            {
                AllocationBar.ColumnDefinitions.Add(new ColumnDefinition());

                // 2px gap between slices; the ends are rounded by 4px.
                var isFirst = i == 0;
                var isLast = i == count - 1;

                var segment = new Border
                {
                    Background = Brush(AllocationSlices[i].ColorHex),
                    CornerRadius = new CornerRadius(isFirst ? 4 : 0, isLast ? 4 : 0, isLast ? 4 : 0, isFirst ? 4 : 0),
                    Margin = new Thickness(0, 0, isLast ? 0 : 2, 0),
                    ToolTip = $"{AllocationSlices[i].Symbol} — {AllocationSlices[i].ValueFormatted} ({AllocationSlices[i].ShareFormatted})"
                };

                Grid.SetColumn(segment, i);
                AllocationBar.Children.Add(segment);
            }
        }

        for (var i = 0; i < count; i++)
        {
            // A minimum weight so slices with a near-zero share stay visible.
            var weight = Math.Max(AllocationSlices[i].Share, 0.6);
            AllocationBar.ColumnDefinitions[i].Width = new GridLength(weight, GridUnitType.Star);

            if (AllocationBar.Children[i] is Border border)
            {
                border.Background = Brush(AllocationSlices[i].ColorHex);
                border.ToolTip = $"{AllocationSlices[i].Symbol} — {AllocationSlices[i].ValueFormatted} ({AllocationSlices[i].ShareFormatted})";
            }
        }
    }

    /// <summary>
    /// Names the holdings the price service could not value, above the totals.
    ///
    /// Without this the only clue was a dash in one column of one row. The money
    /// was missing from the balance, the percentage was computed from a smaller
    /// portfolio than the one actually held, and nothing said so. The banner
    /// states the amount involved and what to do about it.
    /// </summary>
    private void UpdatePriceWarning(int count, decimal cost)
    {
        if (count == 0)
        {
            PriceWarningBanner.Visibility = Visibility.Collapsed;
            return;
        }

        PriceWarningBanner.Visibility = Visibility.Visible;

        var symbols = PortfolioItems
            .Where(p => !p.HasPrice)
            .Select(p => p.Symbol)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var listed = string.Join(", ", symbols.Take(5));
        if (symbols.Count > 5) listed += $" +{symbols.Count - 5} more";

        PriceWarningHeadline.Text = count == 1
            ? "1 holding has no price in the system"
            : $"{count} holdings have no price in the system";

        PriceWarningDetail.Text =
            $"{listed} — $ {cost:N2} at cost is left out of the totals below. " +
            "Open the position with ✎ and tick “I’ll enter the price myself” to value it by hand.";
    }

    /// <summary>
    /// Passes the mouse wheel on to the page.
    ///
    /// A DataGrid marks the wheel handled even when its own scrolling is turned
    /// off, so the event never reached the scrolling page underneath it. The
    /// table became a dead zone: the wheel worked everywhere on the screen except
    /// over the rows, which is most of it.
    /// </summary>
    private void ForwardWheelToPage(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject source) return;

        e.Handled = true;

        var bubbled = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender
        };

        (VisualTreeHelper.GetParent(source) as UIElement)?.RaiseEvent(bubbled);
    }

    /// <summary>Shows data freshness and connection status in the sidebar.</summary>
    private void UpdateStatusBar()
    {
        var last = _marketDataService.LastSuccessfulUpdate;

        // A local failure comes first: prices may still be arriving while the
        // portfolio itself cannot be read, and that is the more serious of the two.
        var error = _refreshError ?? _marketDataService.LastError ?? _catalogService.LoadWarning;

        if (last == DateTime.MinValue)
        {
            ConnectionStatusText.Text = _marketDataService.LastError == null ? "⚪ Waiting for data..." : "🔴 Could not fetch data";
            ConnectionStatusText.Foreground = Brush(_marketDataService.LastError == null ? "#94A3B8" : "#F87171");
            LastUpdateText.Text = error ?? "Loading initial prices.";
        }
        else
        {
            var age = DateTime.Now - last;
            // After two missed passes in a row the data no longer counts as "live".
            var isLive = _marketDataService.LastError == null && age < RefreshInterval + RefreshInterval;

            ConnectionStatusText.Text = isLive ? "🟢 Live data" : "🟡 Data delayed";
            ConnectionStatusText.Foreground = Brush(isLive ? "#34D399" : "#FBBF24");
            LastUpdateText.Text = error ?? $"Last update: {last:HH:mm:ss} ({FormatAge(age)})";
        }

        // Value only — the "USD / TRY" caption is beside it in the layout.
        var rate = _marketDataService.UsdTryRate;
        UsdTryText.Text = rate > 0 ? $"{rate:N4}" : "-";
    }

    private static string FormatAge(TimeSpan age) => age.TotalSeconds switch
    {
        < 5 => "just now",
        < 60 => $"{(int)age.TotalSeconds}s ago",
        < 3600 => $"{(int)age.TotalMinutes}m ago",
        _ => $"{(int)age.TotalHours}h ago"
    };

    /// <summary>
    /// Checks alerts against cached prices; no extra request is made per symbol.
    /// Every alert triggered in the same pass is collected into a single dialog.
    /// </summary>
    private void CheckAlarms()
    {
        if (_alarmDialogOpen) return;

        var triggered = new List<(AlarmItem Alarm, decimal Price)>();

        foreach (var alarm in Alarms.Where(a => !a.IsTriggered))
        {
            if (!_marketDataService.TryGetPrice(alarm.Symbol, out var price)) continue;

            // The alert knows which way it is watching — this used to compare upward only,
            // which made "warn me if it drops below X" impossible to express.
            if (!alarm.IsReached(price)) continue;

            _databaseService.MarkAlarmTriggered(alarm.Id);
            alarm.IsTriggered = true;
            triggered.Add((alarm, price));
        }

        if (triggered.Count == 0) return;

        var lines = triggered.Select(t =>
            $"• {t.Alarm.Symbol} {t.Alarm.DirectionLabel} $ {t.Alarm.TargetPrice:N2} — now $ {PriceFormat.Money(t.Price)}");

        _alarmDialogOpen = true;
        try
        {
            MessageBox.Show(
                "🔔 ALERT TRIGGERED!\n\n" + string.Join("\n", lines),
                "Price Alert", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            _alarmDialogOpen = false;
        }
    }

    private static SolidColorBrush Brush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));

    private async void RefreshNow_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAsync(force: true, includeMarketList: PricesView.Visibility == Visibility.Visible);
    }

    // --- Window caption ----------------------------------------------------

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    private void MaximizeRestore_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// Keeps the maximise button showing what it will do next: the restore glyph
    /// while maximised, the maximise glyph otherwise. A button whose icon never
    /// changes leaves you guessing which state the window is in.
    /// </summary>
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);

        var maximized = WindowState == WindowState.Maximized;

        // Segoe MDL2 Assets: E923 is "restore", E922 is "maximise". Written as
        // escapes so the glyphs survive whatever encoding this file is saved in.
        MaximizeButton.Content = maximized ? "" : "";
        MaximizeButton.ToolTip = maximized ? "Restore" : "Maximise";

        // Maximised with a custom caption, the window would otherwise spill its
        // border past the work area and clip its own edges against the screen.
        Padding = maximized ? new Thickness(7) : new Thickness(0);
    }

    // --- Gezinme ----------------------------------------------------------

    private void NavPortfolio_Click(object sender, RoutedEventArgs e)
    {
        ShowView(PortfolioView, NavPortfolio);
    }

    private async void NavPrices_Click(object sender, RoutedEventArgs e)
    {
        ShowView(PricesView, NavPrices);

        // Do not make the user wait for the list's prices when switching to the tab.
        await RefreshAsync(includeMarketList: true);
    }

    private void NavAlarms_Click(object sender, RoutedEventArgs e)
    {
        ShowView(AlarmsView, NavAlarms);
    }

    private async void NavPerformance_Click(object sender, RoutedEventArgs e)
    {
        ShowView(PerformanceView, NavPerformance);
        await LoadHistoryAsync();
    }

    private void ShowView(UIElement view, Button nav)
    {
        // Typed explicitly: the portfolio screen is a ScrollViewer while the others are
        // Grids, so the array has no single inferred element type.
        foreach (UIElement candidate in new UIElement[] { PortfolioView, PerformanceView, PricesView, AlarmsView })
            candidate.Visibility = ReferenceEquals(candidate, view) ? Visibility.Visible : Visibility.Collapsed;

        SetActiveNav(nav);
    }

    /// <summary>
    /// Marks the current screen in the sidebar.
    ///
    /// Only a flag is set; the appearance lives in the button's style. Setting
    /// Background here directly, as this used to, meant a locally set value that
    /// style triggers cannot override — so hovering the selected item left it
    /// looking selected-and-hovered at once, and the two states were impossible
    /// to tell apart.
    /// </summary>
    private void SetActiveNav(Button active)
    {
        foreach (var button in new[] { NavPortfolio, NavPerformance, NavPrices, NavAlarms })
            button.Tag = ReferenceEquals(button, active) ? "active" : null;
    }

    // --- Performance history ----------------------------------------------

    /// <summary>
    /// Loads and draws the value history. Kept off the live refresh loop on purpose:
    /// a year of daily closes for every holding is a heavy request, and yesterday's
    /// closing prices do not change while you watch.
    /// </summary>
    private async Task LoadHistoryAsync()
    {
        var requestId = ++_historyRequestId;

        ChartEmptyText.Visibility = Visibility.Visible;
        ChartEmptyText.Text = "Loading history...";
        ChartCanvas.Children.Clear();
        HistoryStatusText.Text = string.Empty;

        var positions = PortfolioItems.ToList();
        var sales = Sales.ToList();

        // Always a year, whichever range the chart is set to — see _fullHistory.
        var history = await _historyService.BuildAsync(positions, sales, HistoryRange.OneYear);

        // The range was changed while this was in flight.
        if (requestId != _historyRequestId) return;

        _fullHistory = history.Points;
        HistoryStatusText.Text = history.Warning ?? string.Empty;

        ApplyChartWindow();
        UpdateHistorySummary();
        UpdatePeriodBreakdown();
        RedrawChart();
    }

    /// <summary>Narrows the year of history down to the range the chart is showing.</summary>
    private void ApplyChartWindow()
    {
        var from = DateOnly.FromDateTime(DateTime.Now.AddDays(-_historyRange.Days()));
        _history = _fullHistory.Where(p => p.Date >= from).ToList();

        // A portfolio younger than the selected range would otherwise leave the chart
        // blank; showing everything there is beats showing nothing.
        if (_history.Count == 0) _history = _fullHistory;
    }

    /// <summary>
    /// Where the value and cost lines stand right now, assembled the way the history
    /// is: priced holdings plus the proceeds of anything sold, against what all of it
    /// cost. Anything that cannot be priced is left out of both sides.
    ///
    /// Shared so the Performance figures, the period breakdown and the history series
    /// all mean the same thing. They did not before: "VALUE NOW" was read off the last
    /// daily close while the Portfolio screen showed live prices, so the two screens
    /// quietly disagreed about the same portfolio.
    /// </summary>
    private (decimal Value, decimal Cost) LiveTotals()
    {
        decimal value = 0m;
        decimal cost = 0m;

        foreach (var item in PortfolioItems)
        {
            if (!item.HasPrice) continue;
            value += item.CurrentPrice * item.Quantity;
            cost += item.AveragePrice * item.Quantity;
        }

        foreach (var sale in Sales)
        {
            value += sale.Proceeds;
            cost += sale.CostBasis;
        }

        return (value, cost);
    }

    private void UpdateHistorySummary()
    {
        var (value, cost) = LiveTotals();

        if (_history.Count == 0 && cost <= 0)
        {
            HistoryValueText.Text = "$ 0.00";
            HistoryChangeText.Text = "-";
            HistoryCostText.Text = "$ 0.00";
            return;
        }

        // Portfolio totals always use 2 decimals, like the summary cards. PriceFormat.Money
        // scales its digits to the magnitude, which is right for a unit price spanning
        // SHIB to Bitcoin but wrong here: it renders a small change as "$ 0.3087".
        HistoryValueText.Text = $"$ {value:N2}";
        HistoryCostText.Text = $"$ {cost:N2}";

        // Value against what was paid, NOT value now against value then. Comparing the
        // ends of the line counts money paid in during the period as if it were a gain:
        // adding a second gold purchase mid-period showed "+104%" when the holdings had
        // barely moved.
        var profit = value - cost;
        var percentage = cost > 0 ? profit / cost * 100m : 0m;

        HistoryChangeText.Text = cost > 0
            ? $"{(profit >= 0 ? "+" : "-")}$ {Math.Abs(profit):N2}  ({percentage:+0.00;-0.00;0.00}%)"
            : "-";
        HistoryChangeText.Foreground = Brush(profit >= 0 ? "#34D399" : "#F87171");
    }

    /// <summary>
    /// Recomputes what the portfolio earned over each window of time.
    ///
    /// The live end of the series is assembled exactly the way the history is —
    /// priced holdings plus the proceeds of anything sold, against what all of it
    /// cost. Assembling it any other way would make the newest reading incomparable
    /// with the older ones, and every period figure would be wrong by the difference.
    /// </summary>
    private void UpdatePeriodBreakdown()
    {
        var (liveValue, liveCost) = LiveTotals();

        Periods.Clear();
        foreach (var period in PerformanceBreakdown.Build(_fullHistory, liveValue, liveCost, DateTime.Now))
            Periods.Add(period);

        PeriodsEmptyText.Visibility = _fullHistory.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Restates what has been paid in and taken out. Kept well away from the return
    /// figures: a deposit is not a gain, and this is the panel that says so.
    /// </summary>
    private void UpdateMoneyLedger()
    {
        var ledger = CashFlowLedger.Build(PortfolioItems.ToList(), Sales.ToList());

        StartedWithText.Text = ledger.StartedSummary;
        TopUpsText.Text = ledger.TopUpSummary;
        PaidInText.Text = ledger.TotalInFormatted;
        TakenOutText.Text = ledger.TotalOutFormatted;
        NetInvestedText.Text = ledger.NetInvestedFormatted;

        CashFlows.Clear();
        foreach (var flow in ledger.Flows.Take(12)) CashFlows.Add(flow);

        CashFlowEmptyText.Visibility = ledger.HasFlows ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RedrawChart()
    {
        var drawn = PerformanceChart.Draw(
            ChartCanvas, _history, ChartCanvas.ActualWidth, ChartCanvas.ActualHeight);

        ChartEmptyText.Visibility = drawn ? Visibility.Collapsed : Visibility.Visible;

        if (!drawn && _history.Count == 0)
        {
            ChartEmptyText.Text = PortfolioItems.Count == 0
                ? "No positions yet. Add a transaction and your history will build from its purchase date."
                : "No price history could be retrieved for these holdings.";
        }
        else if (!drawn)
        {
            ChartEmptyText.Text = "Not enough history to draw a line yet — at least two days are needed.";
        }
    }

    private void ChartHost_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawChart();

    private async void HistoryRange_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<HistoryRange>(tag, out var range)) return;

        _historyRange = range;

        foreach (var button in new[] { Range1M, Range3M, Range1Y })
            button.Background = Brush(ReferenceEquals(button, sender) ? "#3B82F6" : "#1E293B");

        // The year is already in hand, so switching range is just a different slice
        // of it — no refetch, and no waiting.
        if (_fullHistory.Count > 0)
        {
            ApplyChartWindow();
            UpdateHistorySummary();
            RedrawChart();
            return;
        }

        await LoadHistoryAsync();
    }

    // --- User actions ------------------------------------------------------

    private void FavoriteToggle_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is MarketItem item)
        {
            item.IsFavorite = !item.IsFavorite;
            if (item.IsFavorite) _databaseService.AddFavorite(item.Symbol);
            else _databaseService.RemoveFavorite(item.Symbol);

            ApplyFilter();
        }
    }

    private async void AddNewTransaction_Click(object sender, RoutedEventArgs e)
    {
        var addWindow = new AddTransactionWindow(_catalogService, _marketDataService) { Owner = this };
        if (addWindow.ShowDialog() == true && addWindow.NewItem != null)
        {
            _databaseService.AddPortfolioItem(addWindow.NewItem);
            await RefreshAsync();
        }
    }

    private async void DeleteTransaction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is PortfolioItem item)
        {
            if (MessageBox.Show($"Are you sure you want to delete {item.Symbol}?", "Delete Transaction", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                _databaseService.DeletePortfolioItem(item.Id);
                await RefreshAsync();
            }
        }
    }

    /// <summary>Corrects an existing position, including its hand-entered price.</summary>
    private async void EditTransaction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PortfolioItem item }) return;

        var dialog = new EditTransactionWindow(item) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.UpdatedItem == null) return;

        _databaseService.UpdatePortfolioItem(dialog.UpdatedItem);
        await RefreshAsync();
    }

    /// <summary>
    /// Records a sale. Unlike deleting, this keeps the trade: what was sold, when,
    /// and what it actually made.
    /// </summary>
    private async void SellTransaction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PortfolioItem item }) return;

        var marketPrice = item.IsManualPrice
            ? item.ManualPrice
            : _marketDataService.TryGetPrice(item.Symbol, out var live) ? live : 0m;

        var dialog = new SellWindow(item, marketPrice, _marketDataService.UsdTryRate) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        if (!_databaseService.SellPortfolioItem(item.Id, dialog.SoldQuantity, dialog.SellPrice, dialog.SaleDate))
        {
            MessageBox.Show(
                "The sale could not be recorded — the position may have changed. Please try again.",
                "Sell", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await RefreshAsync();
    }

    /// <summary>
    /// Reverses a sale recorded by mistake. The units go back into the portfolio —
    /// simply deleting the record would leave them missing.
    /// </summary>
    private async void UndoSale_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SaleItem sale }) return;

        var answer = MessageBox.Show(
            $"Undo the sale of {PriceFormat.Quantity(sale.Quantity)} {sale.Symbol}?\n\n" +
            "The units go back into your portfolio and the sale is removed from your history.",
            "Undo Sale", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        if (!_databaseService.UndoSale(sale.Id))
        {
            MessageBox.Show("That sale could not be found — it may already have been undone.",
                "Undo Sale", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        await RefreshAsync();
    }

    private async void AddAlarm_Click(object sender, RoutedEventArgs e)
    {
        var alarmWindow = new AddAlarmWindow { Owner = this };
        if (alarmWindow.ShowDialog() == true && alarmWindow.NewAlarm != null)
        {
            _databaseService.AddAlarm(alarmWindow.NewAlarm);
            await RefreshAsync();
        }
    }

    private async void DeleteAlarm_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is AlarmItem item)
        {
            if (MessageBox.Show($"Are you sure you want to delete the alert for {item.Symbol}?", "Delete Alert", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                _databaseService.DeleteAlarm(item.Id);
                await RefreshAsync();
            }
        }
    }
}
