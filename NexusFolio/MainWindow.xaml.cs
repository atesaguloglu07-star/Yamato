using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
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
    private readonly BackupService _backupService;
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
    /// The board strip along the top of the Portfolio screen: one chip per asset, in
    /// value order. The same <see cref="PositionGroup"/> instances the table groups
    /// on, so both update from a single refresh.
    /// </summary>
    public ObservableCollection<PositionGroup> Ticker { get; set; } = new();

    /// <summary>What each asset has earned, held and sold alike. See <see cref="AssetContribution"/>.</summary>
    public ObservableCollection<AssetContribution> Contributions { get; set; } = new();

    /// <summary>Copies of the database on disk, newest first.</summary>
    public ObservableCollection<BackupFile> Backups { get; set; } = new();

    /// <summary>Foreign-currency holdings, split into what the asset did and what the rate did.</summary>
    public ObservableCollection<CurrencyEffect> CurrencyEffects { get; set; } = new();

    /// <summary>Realized gains grouped by calendar year — the unit a tax return is written in.</summary>
    public ObservableCollection<TaxYearSummary> TaxYears { get; set; } = new();

    /// <summary>Each category's intended share against what it actually holds.</summary>
    public ObservableCollection<AllocationTarget> AllocationTargets { get; set; } = new();

    /// <summary>The editable version of the same thing, on the Data screen.</summary>
    public ObservableCollection<TargetInputRow> TargetInputs { get; set; } = new();

    /// <summary>
    /// Exchange-rate history per currency, fetched alongside the chart.
    ///
    /// Kept here rather than refetched because the rate on a purchase date does not
    /// change, and the history service already holds it in the same cache the chart
    /// filled.
    /// </summary>
    private readonly Dictionary<string, IReadOnlyList<PricePoint>> _rateHistory =
        new(StringComparer.OrdinalIgnoreCase);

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
        _backupService = new BackupService(_databaseService.DatabasePath);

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

        // Before anything else touches the file. A backup nobody has to remember to
        // make is the only kind that still exists after a busy month.
        RunStartupBackup();

        LoadFavorites();
        InitializeCategoryFilter();
        InitializeBenchmarkPicker();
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
        UpdateMarketsLegend();
    }

    /// <summary>
    /// Says what the "!" means, once, at the top of the list that uses it — and only
    /// once one has actually appeared. A permanent legend for a badge that is usually
    /// absent is noise on every other visit to the screen.
    /// </summary>
    private void UpdateMarketsLegend()
    {
        var unpriced = MarketItems.Count(m => m.IsPriceUnavailable);

        if (unpriced == 0)
        {
            MarketsLegend.Visibility = Visibility.Collapsed;
            return;
        }

        MarketsLegend.Visibility = Visibility.Visible;
        MarketsLegendText.Text = unpriced == 1
            ? "1 asset here has no price feed"
            : $"{unpriced} assets here have no price feed";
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
                existing.Fee = dbItem.Fee;
                existing.Note = dbItem.Note;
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
        // Every position states its share of the portfolio, so the whole is needed
        // before any of the parts can be refreshed.
        var portfolioValue = PortfolioItems.Where(p => p.HasPrice).Sum(p => p.CurrentPrice * p.Quantity);

        // A symbol sold out of the portfolio entirely leaves a group behind with
        // nothing to refresh from. Nothing displays it — the table groups on the rows
        // themselves — so it is dropped rather than kept holding its last totals.
        foreach (var (symbol, group) in _groupBySymbol.ToList())
        {
            var lots = PortfolioItems
                .Where(p => string.Equals(p.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (lots.Count == 0)
            {
                _groupBySymbol.Remove(symbol);
                continue;
            }

            // Profit banked on this asset travels with the position rather than sitting
            // only in the sales list: "what has this investment made me" is one question,
            // and answering half of it in one place and half in another is not an answer.
            var trades = Sales
                .Where(s => string.Equals(s.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                .ToList();

            group.Category = _categoryBySymbol.TryGetValue(symbol, out var category) ? category : string.Empty;
            group.Refresh(lots, trades.Sum(t => t.RealizedProfitLoss), trades.Count, portfolioValue);
        }

        RefreshTicker();

        var breakdown = CategoryPerformance.Build(PortfolioItems, _categoryBySymbol);

        Categories.Clear();
        foreach (var row in breakdown) Categories.Add(row);

        CategoryEmptyText.Visibility = breakdown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        UpdateAllocationTargets(breakdown);

        var noPositions = PortfolioItems.Count == 0;
        PortfolioEmptyText.Visibility = noPositions ? Visibility.Visible : Visibility.Collapsed;
        PortfolioDataGrid.Visibility = noPositions ? Visibility.Collapsed : Visibility.Visible;

        UpdateContributions();
    }

    /// <summary>
    /// Rebuilds the board strip: one chip per asset, biggest holding first.
    ///
    /// Re-ordered only when the set of assets itself changes, not on every pass.
    /// Sorting by value each time would have two holdings of similar size swap
    /// places the moment a price ticked, and a strip that rearranges itself under
    /// the pointer is harder to read than one in a slightly stale order. The chips
    /// stay live either way — the group objects raise their own change
    /// notifications, so the figures update without the list being touched.
    /// </summary>
    private void RefreshTicker()
    {
        var groups = _groupBySymbol.Values.ToList();
        TickerBoard.Visibility = groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var sameAssets = groups.Count == Ticker.Count &&
                         Ticker.All(shown => _groupBySymbol.ContainsKey(shown.Symbol));

        if (sameAssets) return;

        Ticker.Clear();
        foreach (var group in groups
                     .OrderByDescending(g => g.CurrentValue)
                     .ThenBy(g => g.Symbol, StringComparer.OrdinalIgnoreCase))
        {
            Ticker.Add(group);
        }
    }

    /// <summary>
    /// Rebuilds the per-asset earnings list on the Performance screen. Held and sold
    /// assets alike — see <see cref="AssetContribution"/> for why both are needed.
    /// </summary>
    private void UpdateContributions()
    {
        var rows = AssetContribution.Build(PortfolioItems.ToList(), Sales.ToList());

        Contributions.Clear();
        foreach (var row in rows) Contributions.Add(row);

        ContributionsEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
        UpdateTaxYears();
    }

    /// <summary>
    /// Groups the closed trades by calendar year. Rebuilt with the sales list rather
    /// than on the refresh loop: nothing here moves with a price.
    /// </summary>
    private void UpdateTaxYears()
    {
        var years = TaxYearSummary.Build(Sales.ToList(), _categoryBySymbol, DateTime.Now.Year);

        TaxYears.Clear();
        foreach (var year in years) TaxYears.Add(year);

        TaxYearCard.Visibility = years.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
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
            // Which of the three states this asset is in — priced, waiting its turn in
            // the rotation, or carried by nothing — is what the market list marks with
            // the "!". Asked of the service rather than inferred from an empty price:
            // the catalog is priced sixty symbols a pass out of nearly a thousand, so
            // a blank cell here means nothing at all on its own.
            item.IsPriceUnavailable = _marketDataService.IsUnavailable(item.Symbol);

            var quote = _marketDataService.GetQuote(item.Symbol);
            if (quote == null || quote.Price <= 0) continue;

            item.CurrentPrice = quote.Price;
            item.PreviousClose = quote.PreviousClose;
            item.PriceDelayMinutes = quote.DelayMinutes;
        }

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
                // The service only reports this after a pass in which every batch came
                // back, so a network failure leaves holdings unmarked rather than
                // hanging a "no price for this asset" warning on the entire portfolio.
                item.IsPriceUnavailable = _marketDataService.IsUnavailable(item.Symbol);
                continue;
            }

            item.CurrentPrice = quote.Price;
            item.PreviousClose = quote.PreviousClose;
            item.IsPriceUnavailable = false;
            item.PriceDelayMinutes = quote.DelayMinutes;
        }

        foreach (var alarm in Alarms)
        {
            if (_marketDataService.TryGetPrice(alarm.Symbol, out var price)) alarm.CurrentPrice = price;
        }

        // A symbol only becomes known-unavailable once a pass has asked for it, so the
        // legend's count changes as the rotation works through the list — not only
        // when the filter does.
        UpdateMarketsLegend();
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
                unpricedCost += item.TotalCost;
                continue;
            }

            // TotalCost carries the commission. Without it the headline profit is the
            // one figure on the screen that never matches the broker statement.
            totalCost += item.TotalCost;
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

        var profitColor = totalProfitLoss >= 0 ? "#10B981" : "#EF4444";
        TotalProfitLossText.Text = totalProfitLoss >= 0 ? $"+ $ {totalProfitLoss:N2}" : $"- $ {Math.Abs(totalProfitLoss):N2}";
        TotalProfitLossText.Foreground = Brush(profitColor);

        // The direction is carried by a shape as well as by red and green, here and
        // everywhere else a figure moves. Colour alone leaves the eight percent of men
        // who cannot separate the two reading an unlabelled hue.
        TotalProfitLossArrowText.Text = PortfolioItems.Count == 0 ? string.Empty : totalProfitLoss >= 0 ? "▲" : "▼";
        TotalProfitLossArrowText.Foreground = Brush(profitColor);

        TotalProfitLossPercentageText.Text = $"{totalProfitLossPercentage:+0.00;-0.00;0.00}%";
        TotalProfitLossPercentageText.Foreground = Brush(totalProfitLossPercentage >= 0 ? "#34D399" : "#F87171");

        var dailyChange = totalValue - previousValue;
        var dailyChangePercentage = previousValue > 0 ? (dailyChange / previousValue) * 100 : 0;
        var dailyColor = dailyChange >= 0 ? "#34D399" : "#F87171";

        DailyChangeText.Text = previousValue > 0
            ? $"Today  {(dailyChange >= 0 ? "+" : "-")}$ {Math.Abs(dailyChange):N2}  ({dailyChangePercentage:+0.00;-0.00;0.00}%)"
            : "Today  -";
        DailyChangeText.Foreground = Brush(previousValue > 0 ? dailyColor : "#64748B");

        DailyChangeArrowText.Text = previousValue > 0 ? (dailyChange >= 0 ? "▲" : "▼") : string.Empty;
        DailyChangeArrowText.Foreground = Brush(dailyColor);

        // The same balance in lira. Everything is stored and computed in dollars, but
        // the money was spent in lira and that is the figure that means something day
        // to day. Blank rather than zero when the rate has not arrived — a balance of
        // "₺ 0.00" would be read as a balance, not as a missing exchange rate.
        var rate = _marketDataService.UsdTryRate;
        TotalBalanceTryText.Text = rate > 0 ? $"≈ ₺ {totalValue * rate:N2}" : string.Empty;

        UpdateWalletDetail(totalCost + unpricedCost, totalProfitLoss, realized);
        UpdateMoneyLedger();
        UpdatePeriodBreakdown();
        UpdateHistorySummary();
    }

    /// <summary>
    /// Fills in the smaller print on the wallet card and the open profit beside it:
    /// how much is held, what it took to get there, and which single holding is doing
    /// the work.
    ///
    /// The headline figures answer "how much" and stop. A balance of $12,481 says
    /// nothing about whether that is $10,000 well spent or $15,000 badly spent, and a
    /// portfolio up $600 overall can be one asset up $1,400 carrying another down
    /// $800 — which is a different portfolio to own, and worth one line to say so.
    /// </summary>
    /// <param name="invested">What every holding cost, including any that cannot be priced.</param>
    /// <param name="openProfit">Gain still on paper.</param>
    /// <param name="realized">Profit already banked from sales.</param>
    private void UpdateWalletDetail(decimal invested, decimal openProfit, decimal realized)
    {
        var assetCount = _groupBySymbol.Count;
        var lotCount = PortfolioItems.Count;

        WalletHoldingsText.Text = assetCount switch
        {
            0 => string.Empty,
            1 => "1 ASSET",
            _ => $"{assetCount} ASSETS"
        };

        OpenPositionsNoteText.Text = lotCount switch
        {
            0 => string.Empty,
            1 => "on 1 purchase",
            _ => $"across {lotCount} purchases"
        };

        if (invested <= 0)
        {
            WalletFooterText.Text = string.Empty;
            BestWorstText.Text = string.Empty;
            return;
        }

        var allIn = openProfit + realized;
        WalletFooterText.Text =
            $"Put in $ {invested:N2}  ·  earned {(allIn >= 0 ? "+" : "-")}$ {Math.Abs(allIn):N2} all in";

        // Only positions that can actually be valued are eligible. An unpriced holding
        // reports no profit at all, and ranking it against ones that do would name a
        // "worst performer" whose only fault is a missing symbol.
        var ranked = _groupBySymbol.Values.Where(g => g.HasPrice).ToList();

        if (ranked.Count < 2)
        {
            BestWorstText.Text = string.Empty;
            return;
        }

        var best = ranked.MaxBy(g => g.ProfitLoss)!;
        var worst = ranked.MinBy(g => g.ProfitLoss)!;

        BestWorstText.Text =
            $"Best {best.Symbol} {best.ProfitLossFormatted}  ·  Worst {worst.Symbol} {worst.ProfitLossFormatted}";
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
            SidebarUnpricedCard.Visibility = Visibility.Collapsed;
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
            "These are marked with a “!” wherever they appear. Open the position with ✎ " +
            "and tick “I’ll enter the price myself” to value it by hand.";

        // The same warning travels with the user off this screen: a holding missing
        // from every total in the app should not be discoverable only by coming back
        // to the one page that mentions it.
        SidebarUnpricedCard.Visibility = Visibility.Visible;
        SidebarUnpricedText.Text = symbols.Count == 1
            ? $"{symbols[0]} has no price — $ {cost:N2} is missing from your totals."
            : $"{symbols.Count} assets have no price — $ {cost:N2} is missing from your totals.";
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

            // "Last update" is when this app fetched, which is not the same as how old
            // the prices are — and on a Borsa Istanbul holding those differ by half an
            // hour. Saying only the first invites the reader to trust the second.
            var behind = DescribeMarketDelay();

            LastUpdateText.Text = error
                ?? $"Last update: {last:HH:mm:ss} ({FormatAge(age)})"
                   + (behind.Length > 0 ? $"\n{behind}" : string.Empty);
        }

        // Value only — the "USD / TRY" caption is beside it in the layout.
        var rate = _marketDataService.UsdTryRate;
        UsdTryText.Text = rate > 0 ? $"{rate:N4}" : "-";
    }

    /// <summary>
    /// Names the holdings whose prices arrive late, and how late.
    ///
    /// Only the worst offender is named. A portfolio spanning crypto and Borsa
    /// Istanbul has both live and half-hour-old prices in it, and the honest summary
    /// is the oldest one — a reader told "some prices are delayed" learns nothing
    /// they can act on.
    /// </summary>
    private string DescribeMarketDelay()
    {
        var delayed = PortfolioItems
            .Where(p => p.IsPriceDelayed)
            .OrderByDescending(p => p.PriceDelayMinutes)
            .ToList();

        if (delayed.Count == 0) return string.Empty;

        var worst = delayed[0];

        return delayed.Count == 1
            ? $"⏱ {worst.Symbol} is {worst.PriceDelayNote} — its market is quoted late."
            : $"⏱ {delayed.Count} holdings are quoted late, up to {worst.PriceDelayNote}.";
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

        var lines = triggered
            .Select(t => new NotificationLine
            {
                Headline = $"{t.Alarm.Symbol} {t.Alarm.DirectionLabel} $ {t.Alarm.TargetPrice:N2}",
                Detail = $"now $ {PriceFormat.Money(t.Price)}",
                Arrow = t.Alarm.DirectionIcon,
                Color = t.Alarm.DirectionColor
            })
            .ToList();

        ShowNotification(triggered.Count == 1 ? "Price alert" : $"{triggered.Count} price alerts", lines);
    }

    /// <summary>The notice currently on screen, so a second alert replaces it rather than stacking.</summary>
    private NotificationWindow? _notification;

    /// <summary>
    /// Puts a notice in the corner and flashes the taskbar button.
    ///
    /// Replaces the modal dialog alerts used to arrive in, which was the wrong shape
    /// for them twice over: it took keyboard focus from whatever the user was doing,
    /// and it blocked this refresh loop until somebody clicked OK — so an alert that
    /// fired on an unattended machine froze prices until it was dismissed.
    /// </summary>
    private void ShowNotification(string heading, IReadOnlyList<NotificationLine> lines)
    {
        // One notice at a time. A second alert ten seconds later should update what is
        // on screen, not pile another window on top of it.
        _notification?.Close();

        _notification = new NotificationWindow(heading, lines, this);
        _notification.Closed += (_, _) => _notification = null;
        _notification.Show();

        NotificationWindow.FlashTaskbar(this);
        System.Media.SystemSounds.Exclamation.Play();
    }

    // --- Your data ---------------------------------------------------------

    /// <summary>
    /// Takes the day's backup, quietly. Any failure here is reported on the Data
    /// screen rather than in a dialog: the app is starting up, the user asked for a
    /// portfolio and not for a conversation about disk permissions, and a backup that
    /// did not happen is not a reason to block getting to the data.
    /// </summary>
    private void RunStartupBackup()
    {
        try
        {
            _backupService.RunDailyBackup(DateTime.Now);
            _backupError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            _backupError = ex.Message;
        }
    }

    private string? _backupError;

    /// <summary>Rebuilds the backup list and the surrounding status text.</summary>
    private void RefreshDataScreen()
    {
        DatabasePathText.Text = _databaseService.DatabasePath;

        var inflation = _databaseService.GetDecimalSetting(InflationSettingKey, 0m);
        InflationText.Text = inflation.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        InflationStatusText.Foreground = Brush("#64748B");
        InflationStatusText.Text = inflation > 0
            ? $"Performance shows real returns against {inflation:N1}% a year."
            : "Not set — Performance shows nominal figures only.";

        try
        {
            var info = new FileInfo(_databaseService.DatabasePath);
            DatabaseSizeText.Text = info.Exists
                ? $"{info.Length / 1024.0:N0} KB  ·  last written {info.LastWriteTime:MMM d, yyyy HH:mm}"
                : "Not created yet.";
        }
        catch (IOException)
        {
            DatabaseSizeText.Text = string.Empty;
        }

        Backups.Clear();

        IReadOnlyList<BackupFile> files;
        try
        {
            files = _backupService.ListFiles();
        }
        catch (IOException ex)
        {
            BackupStatusText.Text = $"Could not read the backup folder: {ex.Message}";
            BackupsEmptyText.Visibility = Visibility.Visible;
            return;
        }

        foreach (var file in files) Backups.Add(file);

        BackupsEmptyText.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        BackupStatusText.Text = _backupError != null
            ? $"⚠ The automatic backup failed: {_backupError}"
            : files.Count == 0
                ? "One is taken automatically each day the app is opened."
                : $"Taken automatically each day the app is opened — the last {BackupService.KeepDailyBackups} are kept. " +
                  $"Newest: {files[0].TakenAtFormatted}.";

        BackupStatusText.Foreground = Brush(_backupError != null ? "#FBBF24" : "#94A3B8");
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = Path.GetDirectoryName(_databaseService.DatabasePath);
        if (string.IsNullOrEmpty(folder)) return;

        try
        {
            // UseShellExecute is what makes this open Explorer rather than trying to
            // run the folder as a program.
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show($"Could not open the folder.\n\n{folder}", "Your data",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SaveBackupAs_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save a copy of your portfolio",
            FileName = $"nexusfolio-{DateTime.Now:yyyy-MM-dd}.db",
            Filter = "NexusFolio backup (*.db)|*.db|All files (*.*)|*.*",
            AddExtension = true,
            DefaultExt = ".db"
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            _backupService.WriteTo(dialog.FileName);
            RefreshDataScreen();
            MessageBox.Show($"Copy saved.\n\n{dialog.FileName}", "Backup",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            MessageBox.Show($"The copy could not be written.\n\n{ex.Message}", "Backup",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void RestoreFromFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Restore a portfolio backup",
            Filter = "NexusFolio backup (*.db)|*.db|All files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true) return;

        await RestoreAsync(dialog.FileName, Path.GetFileName(dialog.FileName));
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BackupFile file }) return;

        await RestoreAsync(file.Path, $"{file.Name} ({file.TakenAtFormatted})");
    }

    /// <summary>
    /// Replaces the live portfolio with a backup, after asking.
    ///
    /// The confirmation names what is being replaced and what it is being replaced
    /// with, because the files differ only by a date and picking the wrong one is the
    /// most destructive thing available here. A safety copy is taken regardless — the
    /// dialog can be clicked through, and that copy is what makes it survivable.
    /// </summary>
    private async Task RestoreAsync(string path, string label)
    {
        var answer = MessageBox.Show(
            $"Replace your current portfolio with:\n\n{label}\n\n" +
            "Everything recorded since that copy was taken will be gone from the app. " +
            "A copy of the current database is set aside first, in the backups folder.",
            "Restore backup", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes) return;

        string safety;
        try
        {
            safety = _backupService.RestoreFrom(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                      or SqliteException or InvalidOperationException
                                      or FileNotFoundException)
        {
            MessageBox.Show($"Nothing was changed.\n\n{ex.Message}", "Restore backup",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // The restored file may predate a column the app has since added, so the
        // schema upgrade runs again before anything reads from it.
        _databaseService.InitializeDatabase();

        // Groups are keyed by symbol and survive a refresh on purpose; after a restore
        // they would describe a portfolio that no longer exists.
        _groupBySymbol.Clear();
        PortfolioItems.Clear();
        Sales.Clear();
        Alarms.Clear();

        LoadFavorites();
        ApplyFilter();
        await RefreshAsync(force: true);
        await LoadHistoryAsync();
        RefreshDataScreen();

        MessageBox.Show(
            $"Portfolio restored.\n\nThe database it replaced was set aside as:\n{Path.GetFileName(safety)}",
            "Restore backup", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // --- Target allocation --------------------------------------------------

    private const string TargetsSettingKey = "allocation.targets";

    /// <summary>
    /// Compares each category against its intended share.
    ///
    /// The drift panel appears only once targets exist. A column of dashes on a
    /// portfolio with no plan is a column asking to be ignored, and the rest of the
    /// card still works without it.
    /// </summary>
    private void UpdateAllocationTargets(IReadOnlyList<CategoryPerformance> breakdown)
    {
        var targets = AllocationTarget.Parse(_databaseService.GetSetting(TargetsSettingKey));
        var rows = AllocationTarget.Build(breakdown, targets);

        AllocationTargets.Clear();
        foreach (var row in rows) AllocationTargets.Add(row);

        var hasTargets = rows.Any(r => r.HasTarget);
        DriftList.Visibility = hasTargets ? Visibility.Visible : Visibility.Collapsed;

        if (!hasTargets)
        {
            DriftSummaryText.Text = "No targets set — you can add them under Data.";
            return;
        }

        var off = rows.Where(r => r.IsOffTarget).ToList();

        DriftSummaryText.Text = off.Count == 0
            ? "Every category is within " + AllocationTarget.DriftThreshold.ToString("0.#") + " points of its target."
            : off.Count == 1
                ? $"{off[0].Category} is {off[0].Action}."
                : $"{off.Count} categories are off target — the largest is {off[0].Category}, {off[0].Action}.";

        DriftSummaryText.Foreground = Brush(off.Count == 0 ? "#34D399" : "#FBBF24");
    }

    /// <summary>Fills the editable list on the Data screen from the categories actually held.</summary>
    private void RefreshTargetInputs()
    {
        var targets = AllocationTarget.Parse(_databaseService.GetSetting(TargetsSettingKey));

        // Categories held, plus any that only exist as a target — dropping the latter
        // would silently delete a plan the moment its category was sold out of.
        var names = Categories.Select(c => c.Category)
            .Concat(targets.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.CurrentCulture)
            .ToList();

        TargetInputs.Clear();

        foreach (var name in names)
        {
            var held = Categories.FirstOrDefault(c =>
                string.Equals(c.Category, name, StringComparison.OrdinalIgnoreCase));

            TargetInputs.Add(new TargetInputRow
            {
                Category = name,
                CurrentNote = held != null
                    ? $"{held.ShareFormatted} held  ·  {held.ValueFormatted}"
                    : "nothing held",
                TargetText = targets.TryGetValue(name, out var value)
                    ? value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
                    : string.Empty
            });
        }

        TargetsEmptyText.Visibility = names.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveTargets_Click(object sender, RoutedEventArgs e)
    {
        var targets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in TargetInputs)
        {
            var raw = row.TargetText?.Trim() ?? string.Empty;
            if (raw.Length == 0) continue;

            if (!NumberInput.TryParse(raw, out var value) || value < 0 || value > 100)
            {
                TargetsStatusText.Foreground = Brush("#F87171");
                TargetsStatusText.Text = $"{row.Category}: enter a percentage between 0 and 100, or leave it blank.";
                return;
            }

            if (value > 0) targets[row.Category] = (double)value;
        }

        _databaseService.SetSetting(TargetsSettingKey, AllocationTarget.Format(targets));

        var total = targets.Values.Sum();

        TargetsStatusText.Foreground = Brush(Math.Abs(total - 100) < 0.5 ? "#34D399" : "#FBBF24");

        // Not enforced. Someone may deliberately leave a slice unplanned, or be part
        // way through writing the plan down — refusing to save would lose the work.
        TargetsStatusText.Text = targets.Count == 0
            ? "Targets cleared."
            : Math.Abs(total - 100) < 0.5
                ? "Saved. Performance now shows how far each category has drifted."
                : $"Saved — but the targets add up to {total:N0}%, not 100%.";

        UpdateAllocationTargets(Categories.ToList());
    }

    private async void SaveInflation_Click(object sender, RoutedEventArgs e)
    {
        if (!NumberInput.TryParse(InflationText.Text, out var rate) || rate < 0 || rate > 1000)
        {
            InflationStatusText.Foreground = Brush("#F87171");
            InflationStatusText.Text = "Enter a percentage between 0 and 1000. 0 turns the comparison off.";
            return;
        }

        _databaseService.SetDecimalSetting(InflationSettingKey, rate);

        InflationStatusText.Foreground = Brush("#34D399");
        InflationStatusText.Text = rate <= 0
            ? "Turned off. The Performance screen shows nominal figures only."
            : $"Saved. Performance now also shows what your money buys, against {rate:N1}% a year.";

        // The Performance screen may already be built from the old rate.
        if (_fullHistory.Count > 0) UpdateRealReturn();
        else await LoadHistoryAsync();
    }

    private void ExportPortfolio_Click(object sender, RoutedEventArgs e) =>
        Export("holdings", $"nexusfolio-holdings-{DateTime.Now:yyyy-MM-dd}.csv",
            () => CsvExport.Portfolio(PortfolioItems));

    private void ExportSales_Click(object sender, RoutedEventArgs e) =>
        Export("sales", $"nexusfolio-sales-{DateTime.Now:yyyy-MM-dd}.csv",
            () => CsvExport.Sales(Sales));

    /// <summary>
    /// Writes one CSV. UTF-8 with a BOM: without it Excel reads the file as the
    /// machine's ANSI codepage and every Turkish company name comes out mangled.
    /// </summary>
    private void Export(string what, string suggestedName, Func<string> build)
    {
        var dialog = new SaveFileDialog
        {
            Title = $"Export {what}",
            FileName = suggestedName,
            Filter = "CSV file (*.csv)|*.csv|All files (*.*)|*.*",
            AddExtension = true,
            DefaultExt = ".csv"
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, build(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            ExportStatusText.Foreground = Brush("#34D399");
            ExportStatusText.Text = $"Exported to {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ExportStatusText.Foreground = Brush("#F87171");
            ExportStatusText.Text = $"Could not write the file: {ex.Message}";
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

    private void NavData_Click(object sender, RoutedEventArgs e)
    {
        ShowView(DataView, NavData);

        // Read from disk on arrival rather than kept in step by the refresh loop: the
        // backup folder changes once a day, and polling it every ten seconds would be
        // filesystem traffic in exchange for nothing.
        RefreshDataScreen();
        RefreshTargetInputs();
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
        foreach (UIElement candidate in new UIElement[] { PortfolioView, PerformanceView, PricesView, AlarmsView, DataView })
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
        foreach (var button in new[] { NavPortfolio, NavPerformance, NavPrices, NavAlarms, NavData })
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

        // Reached only through async void click handlers (NavPerformance, HistoryRange,
        // …), so anything that escapes here tears the whole app down rather than just
        // failing the chart. The live refresh loop already guards itself this way; the
        // Performance path did not, which is how a short Yahoo series could close the app.
        try
        {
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

            await LoadBenchmarkAsync(requestId);
            if (requestId != _historyRequestId) return;
            RedrawChart();

            await LoadCurrencyEffectAsync(requestId);
        }
        catch (Exception ex)
        {
            if (requestId != _historyRequestId) return;
            ChartCanvas.Children.Clear();
            ChartEmptyText.Visibility = Visibility.Visible;
            ChartEmptyText.Text = "Could not load history.";
            HistoryStatusText.Text = ex.Message;
        }
    }

    /// <summary>
    /// Works out how much of each foreign holding's return came from the exchange
    /// rate rather than from the asset.
    ///
    /// Needs the rate on the day each position was bought, which is a historical
    /// series — so it runs with the chart rather than on the live refresh loop. Past
    /// rates do not change, and the history service already has them cached from
    /// building the chart itself.
    /// </summary>
    private async Task LoadCurrencyEffectAsync(int requestId)
    {
        var currencies = PortfolioItems
            .Where(p => p.HasPrice && !p.IsManualPrice)
            .Select(p => _marketDataService.CurrencyOfSymbol(p.Symbol))
            .Where(c => !string.IsNullOrWhiteSpace(c) && !string.Equals(c, "USD", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var currency in currencies)
        {
            if (_rateHistory.ContainsKey(currency)) continue;

            var points = await _historyService.GetRateHistoryAsync(currency, HistoryRange.OneYear);
            if (points.Count > 0) _rateHistory[currency] = points;
        }

        // The range changed, or a restore emptied the portfolio, while this was in flight.
        if (requestId != _historyRequestId) return;

        UpdateCurrencyEffect();
        UpdateRealReturn();
    }

    /// <summary>Annual inflation, as a percentage. 0 means the comparison is switched off.</summary>
    private const string InflationSettingKey = "inflation.annual.percent";

    /// <summary>
    /// Compares the balance against what it can buy.
    ///
    /// Needs the lira rate on each purchase date, so it shares the history the
    /// currency card already fetched. Shown only once a rate has been entered: an
    /// inflation figure nobody supplied would be a guess presented as a measurement.
    /// </summary>
    private void UpdateRealReturn()
    {
        var inflation = _databaseService.GetDecimalSetting(InflationSettingKey, 0m);
        var rateNow = _marketDataService.UsdTryRate;

        _rateHistory.TryGetValue("TRY", out var lira);

        var result = RealReturn.Build(
            PortfolioItems.ToList(),
            Sales.ToList(),
            date => lira == null ? null : PortfolioSeriesBuilder.CloseOn(lira, date),
            rateNow,
            inflation,
            DateTime.Now);

        RealReturnCard.Visibility = result.HasData ? Visibility.Visible : Visibility.Collapsed;
        if (!result.HasData) return;

        RealReturnSubtitleText.Text =
            $"Measured against {result.AnnualInflation:N0}% a year, compounded over how long each purchase has been held.";

        RealReturnValueText.Text = result.RealFormatted;
        RealReturnValueText.Foreground = Brush(result.RealColor);
        RealReturnArrowText.Text = result.RealArrow;
        RealReturnArrowText.Foreground = Brush(result.RealColor);
        RealReturnPercentText.Text = $"{result.RealPercentageFormatted}  ·  ≈ $ {result.RealGainUsd:N2}";

        RealReturnVerdictText.Text = result.Verdict;

        RealInvestedText.Text = result.InvestedFormatted;
        RealBreakEvenText.Text = result.InflationAdjustedFormatted;
        RealInflationCostText.Text = $"{result.InflationCostFormatted} of it is inflation";
        RealValueText.Text = result.ValueFormatted;
        RealNominalText.Text = result.NominalFormatted;
        RealNominalPercentText.Text = result.NominalPercentageFormatted;
    }

    private void UpdateCurrencyEffect()
    {
        var rows = CurrencyEffect.Build(
            PortfolioItems.ToList(),
            _marketDataService.CurrencyOfSymbol,
            _rateHistory,
            _marketDataService.RateFor);

        CurrencyEffects.Clear();
        foreach (var row in rows) CurrencyEffects.Add(row);

        // Nothing to split when every holding is already priced in dollars. A card
        // full of zeroes on a crypto-only portfolio is worse than no card.
        CurrencyEffectCard.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (rows.Count == 0) return;

        var measurable = rows.Where(r => r.IsMeasurable).ToList();

        var fromAsset = measurable.Sum(r => r.FromAsset);
        var fromCurrency = measurable.Sum(r => r.FromCurrency);
        var net = rows.Sum(r => r.Total);

        CurrencyEffectTotalText.Text = net >= 0 ? $"+$ {net:N2}" : $"-$ {Math.Abs(net):N2}";
        CurrencyEffectTotalText.Foreground = Brush(net >= 0 ? "#10B981" : "#EF4444");

        if (measurable.Count == 0)
        {
            CurrencyEffectSummaryText.Text =
                "The exchange rate on your purchase dates could not be retrieved, so the split is unavailable.";
            return;
        }

        var assetPart = fromAsset >= 0
            ? $"the assets themselves added $ {fromAsset:N2}"
            : $"the assets themselves lost $ {Math.Abs(fromAsset):N2}";

        var ratePart = fromCurrency >= 0
            ? $"the exchange rate added $ {fromCurrency:N2}"
            : $"the exchange rate cost you $ {Math.Abs(fromCurrency):N2}";

        CurrencyEffectSummaryText.Text =
            $"Across {(measurable.Count == 1 ? "this holding" : $"these {measurable.Count} holdings")}, " +
            $"{assetPart} and {ratePart}.";
    }

    /// <summary>
    /// The benchmark narrowed to the range on screen, so switching to 1M does not
    /// leave a year of benchmark against a month of portfolio.
    /// </summary>
    private IReadOnlyList<PricePoint>? BenchmarkForWindow()
    {
        if (_benchmarkSeries.Count == 0 || _history.Count == 0) return null;

        var from = _history[0].Date;
        return _benchmarkSeries.Where(p => p.Date >= from).ToList();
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
            cost += item.TotalCost;
        }

        foreach (var sale in Sales)
        {
            value += sale.Proceeds;
            cost += sale.CostBasis;
        }

        return (value, cost);
    }

    /// <summary>
    /// What the lots the price service cannot value cost to open.
    ///
    /// Needed wherever the money paid in is counted from the ledger — which knows
    /// every purchase — while the value beside it comes from <see cref="LiveTotals"/>,
    /// which knows only the priced ones. Left unreconciled, an unpriced holding is
    /// money in with nothing to show for it, and the gap is reported as a loss of
    /// exactly its cost.
    /// </summary>
    private decimal UnpricedCost()
    {
        decimal cost = 0m;

        foreach (var item in PortfolioItems)
            if (!item.HasPrice) cost += item.TotalCost;

        return cost;
    }

    /// <summary>
    /// Fills in where the balance started, what was added to it, and where it is now.
    ///
    /// "Opened with $1,000, have $1,600" reads as a $600 gain and stops being true
    /// the moment any money is paid in — $500 added raises the balance by $500
    /// without a holding having moved. What was added is therefore subtracted before
    /// the profit is worked out, and given a column of its own so the subtraction is
    /// visible rather than something the reader has to take on trust.
    /// </summary>
    private void UpdateHistorySummary()
    {
        var (value, cost) = LiveTotals();

        // The ledger counts every purchase, priced or not, because it is about money
        // that left the account. LiveTotals counts only what can be valued. Carrying
        // the unpriced lots at what they cost puts both sides over the same holdings:
        // they neither help nor hurt the profit, which is the honest answer for a
        // holding whose price is unknown — rather than a loss of its whole cost, which
        // is what subtracting a baseline that includes them from a value that does not
        // produced.
        var journey = BalanceJourney.Build(
            CashFlowLedger.Build(PortfolioItems.ToList(), Sales.ToList()),
            value + UnpricedCost());

        if (_history.Count == 0 && cost <= 0)
        {
            JourneyStartText.Text = "$ 0.00";
            JourneyStartDateText.Text = string.Empty;
            JourneyAddedText.Text = "$ 0.00";
            JourneyAddedNoteText.Text = string.Empty;
            JourneyArrowText.Text = string.Empty;
            JourneyVerdictText.Visibility = Visibility.Collapsed;

            HistoryValueText.Text = "$ 0.00";
            HistoryChangeText.Text = "-";
            HistoryCostText.Text = string.Empty;
            return;
        }

        JourneyStartText.Text = journey.StartedWithFormatted;
        JourneyStartDateText.Text = journey.StartedOnFormatted;
        JourneyAddedText.Text = journey.AddedSinceFormatted;
        JourneyAddedNoteText.Text = journey.TopUpSummary;

        // Portfolio totals always use 2 decimals, like the summary cards. PriceFormat.Money
        // scales its digits to the magnitude, which is right for a unit price spanning
        // SHIB to Bitcoin but wrong here: it renders a small change as "$ 0.3087".
        HistoryValueText.Text = $"$ {value:N2}";
        HistoryCostText.Text = $"{journey.BaselineFormatted} put in altogether";

        // Value against what was paid, NOT value now against value then. Comparing the
        // ends of the line counts money paid in during the period as if it were a gain:
        // adding a second gold purchase mid-period showed "+104%" when the holdings had
        // barely moved.
        HistoryChangeText.Text = journey.HasData
            ? $"{journey.ProfitLossFormatted}  ({journey.PercentageFormatted})"
            : "-";
        HistoryChangeText.Foreground = Brush(journey.Color);

        JourneyArrowText.Text = journey.HasData ? journey.Arrow : string.Empty;
        JourneyArrowText.Foreground = Brush(journey.Color);

        JourneyVerdictText.Text = journey.Verdict;
        JourneyVerdictText.Visibility = journey.HasData ? Visibility.Visible : Visibility.Collapsed;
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

    // --- Benchmark ---------------------------------------------------------

    private const string BenchmarkSettingKey = "chart.benchmark";

    /// <summary>
    /// What the chart can be compared against.
    ///
    /// Four, not forty. The question is "would I have done better leaving it in
    /// something obvious", and the obvious things for this portfolio are gold, the
    /// local index, the global one, and Bitcoin. A longer list turns a comparison
    /// into a shopping trip.
    /// </summary>
    private static readonly (string Label, string Symbol)[] Benchmarks =
    {
        ("Nothing", ""),
        ("Gold", "GC=F"),
        ("BIST 100", "XU100.IS"),
        ("S&P 500", "^GSPC"),
        ("Bitcoin", "BTC-USD")
    };

    /// <summary>The benchmark line, aligned to the same days as the chart. Empty when none is chosen.</summary>
    private IReadOnlyList<PricePoint> _benchmarkSeries = Array.Empty<PricePoint>();

    private void InitializeBenchmarkPicker()
    {
        foreach (var (label, _) in Benchmarks) BenchmarkPicker.Items.Add(label);

        var saved = _databaseService.GetSetting(BenchmarkSettingKey);
        var index = Array.FindIndex(Benchmarks, b => b.Symbol == saved);

        BenchmarkPicker.SelectedIndex = index >= 0 ? index : 0;
    }

    private string SelectedBenchmarkSymbol =>
        BenchmarkPicker.SelectedIndex >= 0 && BenchmarkPicker.SelectedIndex < Benchmarks.Length
            ? Benchmarks[BenchmarkPicker.SelectedIndex].Symbol
            : string.Empty;

    private string SelectedBenchmarkLabel =>
        BenchmarkPicker.SelectedIndex >= 0 && BenchmarkPicker.SelectedIndex < Benchmarks.Length
            ? Benchmarks[BenchmarkPicker.SelectedIndex].Label
            : string.Empty;

    private async void Benchmark_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Fires once during InitializeComponent, before the database field exists.
        if (_databaseService == null) return;

        _databaseService.SetSetting(BenchmarkSettingKey, SelectedBenchmarkSymbol);

        await LoadBenchmarkAsync(_historyRequestId);
        RedrawChart();
    }

    /// <summary>
    /// Fetches the benchmark's history and works out what the same money would be
    /// worth in it.
    ///
    /// Not a simple "index up 12%, so scale the balance by 12%": money paid in last
    /// week would then be credited with a year of the benchmark's gains, and on a
    /// rising benchmark that alone decides which line comes out on top.
    /// </summary>
    private async Task LoadBenchmarkAsync(int requestId)
    {
        var symbol = SelectedBenchmarkSymbol;

        if (string.IsNullOrEmpty(symbol) || _fullHistory.Count == 0)
        {
            _benchmarkSeries = Array.Empty<PricePoint>();
            UpdateBenchmarkLegend();
            return;
        }

        var series = await _historyService.GetBenchmarkSeriesAsync(symbol, HistoryRange.OneYear);

        if (requestId != _historyRequestId) return;

        _benchmarkSeries = PortfolioSeriesBuilder.BuildBenchmark(
            PortfolioItems.ToList(),
            Sales.ToList(),
            series,
            _fullHistory.Select(p => p.Date).ToList());

        UpdateBenchmarkLegend();
    }

    /// <summary>
    /// Names the line and says who won, in money. "Your portfolio is ahead" is the
    /// answer being looked for; a coloured line on its own leaves it to be estimated
    /// by eye from two overlapping curves.
    /// </summary>
    private void UpdateBenchmarkLegend()
    {
        var label = SelectedBenchmarkLabel;
        var hasLine = _benchmarkSeries.Count >= 2 && !string.IsNullOrEmpty(SelectedBenchmarkSymbol);

        BenchmarkLegend.Visibility = hasLine ? Visibility.Visible : Visibility.Collapsed;
        BenchmarkVerdictText.Visibility = hasLine ? Visibility.Visible : Visibility.Collapsed;

        if (!hasLine) return;

        BenchmarkLegendText.Text = $"Same money in {label}";

        var (value, _) = LiveTotals();
        var benchmarkNow = _benchmarkSeries[^1].Close;
        var difference = value - benchmarkNow;

        BenchmarkVerdictText.Text = difference >= 0
            ? $"Your portfolio is $ {difference:N2} ahead of putting the same money into {label} on the same days " +
              $"— $ {value:N2} against $ {benchmarkNow:N2}."
            : $"{label} would have been $ {Math.Abs(difference):N2} better — $ {benchmarkNow:N2} against your $ {value:N2}.";

        BenchmarkVerdictText.Foreground = Brush(difference >= 0 ? "#CBD5E1" : "#D8C9A4");
    }

    private void RedrawChart()
    {
        var drawn = PerformanceChart.Draw(
            ChartCanvas, _history, ChartCanvas.ActualWidth, ChartCanvas.ActualHeight,
            BenchmarkForWindow());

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

    /// <summary>
    /// Opens one asset's price history.
    ///
    /// The market list can say what something costs today and how it moved since
    /// yesterday, and nothing else — enough to notice a price, not enough to judge
    /// it. A 3% fall means one thing after a year of climbing and another after six
    /// months of the same.
    /// </summary>
    private void MarketRow_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Starring is its own action. A second click on the star means "unstar", not
        // "and also open a window" — it is tagged in XAML so it can be told apart.
        if (e.OriginalSource is FrameworkElement { Tag: "star" }) return;

        // The header and the empty area below the rows both raise this. Only a click
        // that landed on a row has an asset behind it.
        if (e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(PricesGrid, source) is not DataGridRow { Item: MarketItem asset }) return;

        new AssetChartWindow(asset, _historyService) { Owner = this }.ShowDialog();
    }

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

    /// <summary>
    /// Looks up what the holdings should have paid in dividends and offers to record it.
    ///
    /// Nothing is written without the review dialog. The estimate cannot know about
    /// withholding tax, a payment the broker has not passed on, or a figure copied
    /// from an actual statement — and overwriting that last one silently would
    /// replace a fact with a guess.
    /// </summary>
    private async void CheckDividends_Click(object sender, RoutedEventArgs e)
    {
        var positions = PortfolioItems.Where(p => !p.IsManualPrice).ToList();

        if (positions.Count == 0)
        {
            MessageBox.Show("Nothing to check — there are no live-priced holdings.",
                "Dividends", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        CheckDividendsButton.IsEnabled = false;
        CheckDividendsButton.Content = "Checking…";

        try
        {
            var estimates = await FindDividendsAsync(positions);

            if (estimates.Count == 0)
            {
                MessageBox.Show(
                    "No dividends found that are not already recorded.\n\n" +
                    "Crypto and commodities do not pay any, and a stock bought since its " +
                    "last ex-dividend date has not earned one yet.",
                    "Dividends", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new DividendReviewWindow(estimates) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Accepted.Count == 0) return;

            foreach (var (id, amount) in dialog.Accepted)
            {
                var item = PortfolioItems.FirstOrDefault(p => p.Id == id);
                if (item == null) continue;

                item.DividendIncome = amount;
                _databaseService.UpdatePortfolioItem(item);
            }

            await RefreshAsync(force: true);
        }
        finally
        {
            CheckDividendsButton.IsEnabled = true;
            CheckDividendsButton.Content = "Check dividends";
        }
    }

    /// <summary>
    /// Fetches the payment history for each holding and works out what it implies.
    /// Rates are fetched only for the currencies actually needed, and reuse whatever
    /// the Performance screen already put in the cache.
    /// </summary>
    private async Task<List<DividendEstimate>> FindDividendsAsync(List<PortfolioItem> positions)
    {
        var payments = new Dictionary<string, IReadOnlyList<DividendPayment>>(StringComparer.OrdinalIgnoreCase);

        // Only the symbols that could pay one. A portfolio of thirteen holdings is
        // usually four or five candidates once crypto, gram gold and futures are out,
        // and each one skipped is a request that cannot sit on a timeout.
        var candidates = positions
            .Select(p => p.Symbol)
            .Where(DividendEstimate.CanPayDividends)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Fetched together rather than one after another. The list is short by the
        // time it gets here, so this is a handful of requests at once — not the
        // hundreds-per-pass load the live refresh has to rate-limit itself against.
        var results = await Task.WhenAll(candidates.Select(async symbol =>
            (Symbol: symbol, History: await _historyService.GetDividendsAsync(symbol, HistoryRange.OneYear))));

        foreach (var (symbol, history) in results)
        {
            if (history.Count > 0) payments[symbol] = history;
        }

        // Only the currencies a payment actually arrived in.
        foreach (var currency in payments.Values
                     .SelectMany(list => list.Select(p => p.Currency))
                     .Where(c => !string.Equals(c, "USD", StringComparison.OrdinalIgnoreCase))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (_rateHistory.ContainsKey(currency)) continue;

            var rates = await _historyService.GetRateHistoryAsync(currency, HistoryRange.OneYear);
            if (rates.Count > 0) _rateHistory[currency] = rates;
        }

        return DividendEstimate.Build(
            positions,
            payments,
            (currency, date) => _rateHistory.TryGetValue(currency, out var series)
                ? PortfolioSeriesBuilder.CloseOn(series, date)
                : null);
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

        if (!_databaseService.SellPortfolioItem(
                item.Id, dialog.SoldQuantity, dialog.SellPrice, dialog.SaleDate, dialog.SellFee))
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
        // The market service goes with it so "5% below" can be turned into a level.
        var alarmWindow = new AddAlarmWindow(string.Empty, _marketDataService) { Owner = this };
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
