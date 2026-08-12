using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BorsaTakipUI.Models;
using BorsaTakipUI.Services;

namespace BorsaTakipUI;

public partial class MainWindow : Window
{
    /// <summary>Portföy, alarm ve favorilerin yenilenme aralığı. Bunlar her zaman canlıdır.</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);

    /// <summary>Piyasa listesi kaç turda bir güncellensin (2 → 20 saniye).</summary>
    private const int MarketRefreshEveryNTicks = 2;

    /// <summary>
    /// Piyasa listesinden tek turda kaç sembol çekilsin. Katalog yüzlerce varlık içerdiği
    /// için hepsi her turda çekilemez (20'lik gruplar → onlarca istek → HTTP 429).
    /// Bunun yerine listede sırayla dolaşılır; birkaç tur içinde tamamı güncellenir.
    /// </summary>
    private const int MarketSymbolsPerTick = 60;

    /// <summary>Tek turda istenecek toplam sembol için güvenlik sınırı.</summary>
    private const int MaxSymbolsPerRefresh = 120;

    private const string AllCategories = "Tüm Kategoriler";

    private readonly DatabaseService _databaseService;
    private readonly MarketDataService _marketDataService;
    private readonly AssetCatalogService _catalogService;
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _statusTimer;

    // Tur üst üste binmesin diye; yalnızca UI thread'inden okunur/yazılır.
    private bool _isRefreshing;
    private bool _alarmDialogOpen;

    private int _tickCounter;
    private int _marketCursor;
    private int _matchCount;

    private string _searchQuery = string.Empty;
    private string _selectedCategory = AllCategories;
    private bool _favoritesOnly;

    /// <summary>Katalogdaki tüm varlıklar (filtrelenmemiş).</summary>
    private readonly List<MarketItem> _allMarketAssets;

    /// <summary>Filtre sonucu ekranda gösterilen varlıklar.</summary>
    public ObservableCollection<MarketItem> MarketItems { get; set; } = new();
    public ObservableCollection<PortfolioItem> PortfolioItems { get; set; } = new();
    public ObservableCollection<AlarmItem> Alarms { get; set; } = new();

    /// <summary>Varlık dağılımı çubuğunun ve altındaki değer listesinin kaynağı.</summary>
    public ObservableCollection<AllocationSlice> AllocationSlices { get; set; } = new();

    /// <summary>Sembol → renk slotu. Renk varlığa bağlıdır, değer sırasına değil.</summary>
    private readonly Dictionary<string, int> _slotBySymbol = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        _databaseService = new DatabaseService();
        _marketDataService = new MarketDataService();
        _catalogService = new AssetCatalogService();

        _allMarketAssets = _catalogService.CreateMarketItems();
        _marketDataService.RegisterNativeQuoteSymbols(_catalogService.NativeQuoteSymbols);

        _refreshTimer = new DispatcherTimer { Interval = RefreshInterval };
        _refreshTimer.Tick += async (s, e) => await OnRefreshTickAsync();

        // Veri yaşı ("3 sn önce") ağ isteği olmadan da saniyede bir tazelenir.
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick += (s, e) => UpdateStatusBar();

        PricesGrid.ItemsSource = MarketItems;
        PortfolioDataGrid.ItemsSource = PortfolioItems;
        AlarmsGrid.ItemsSource = Alarms;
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

    /// <summary>Arama kutusu ve kategori seçimine göre gösterilecek listeyi kurar.</summary>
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
            .OrderByDescending(x => x.IsFavorite) // Beğenilenler en üstte
            .ThenBy(x => x.Category, StringComparer.CurrentCulture)
            .ThenBy(x => x.Name, StringComparer.CurrentCulture)
            .ToList();

        _matchCount = matched.Count;
        _marketCursor = 0; // Yeni listede fiyat çekmeye baştan başla

        MarketItems.Clear();
        foreach (var item in matched) MarketItems.Add(item);

        UpdateResultCount();
    }

    private void UpdateResultCount()
    {
        var scope = _matchCount == _allMarketAssets.Count
            ? $"{_allMarketAssets.Count} varlık listeleniyor"
            : $"{_allMarketAssets.Count} varlık içinden {_matchCount} sonuç";

        // Uzun listede fiyatlar sırayla dolar; boş görünen satırların nedeni budur.
        if (_matchCount > MarketSymbolsPerTick)
        {
            var seconds = (int)Math.Ceiling((double)_matchCount / MarketSymbolsPerTick)
                          * MarketRefreshEveryNTicks * (int)RefreshInterval.TotalSeconds;
            scope += $"  ·  fiyatlar sırayla güncelleniyor (tam tur ~{seconds} sn) — aramayla daraltırsanız anlık olur";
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

        // Piyasa listesi yalnızca Fiyatlar sekmesi açıkken ve birkaç turda bir güncellenir.
        var includeMarketList = PricesView.Visibility == Visibility.Visible
                                && _tickCounter % MarketRefreshEveryNTicks == 0;

        await RefreshAsync(includeMarketList: includeMarketList);
    }

    /// <summary>
    /// Tek yenileme turu. İstek yükünü sınırlamak için semboller önceliklendirilir:
    /// portföy, alarmlar ve favoriler her turda; geniş piyasa listesi ise sırayla ve
    /// yalnızca ekranda açıkken güncellenir.
    /// </summary>
    /// <param name="force">Manuel yenilemede hata sonrası bekleme süresini yok sayar.</param>
    /// <param name="includeMarketList">Piyasa listesinden de sembol çekilsin mi.</param>
    private async Task RefreshAsync(bool force = false, bool includeMarketList = false)
    {
        // Önceki tur bitmediyse (yavaş ağ) yenisini başlatma.
        if (_isRefreshing) return;
        _isRefreshing = true;

        try
        {
            SyncPortfolioFromDatabase();
            SyncAlarmsFromDatabase();

            var symbols = CollectSymbolsToRefresh(includeMarketList);
            await _marketDataService.RefreshAsync(symbols, force);

            // await sonrası UI thread'ine dönülür; Dispatcher.Invoke gerekmez.
            ApplyPrices();
            UpdateSummary();
            UpdateAllocation();
            UpdateStatusBar();
            CheckAlarms();
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    /// <summary>Bu turda fiyatı çekilecek sembolleri önceliğe göre toplar.</summary>
    private List<string> CollectSymbolsToRefresh(bool includeMarketList)
    {
        var symbols = new List<string>();

        // Öncelik 1: kullanıcının parasının bağlı olduğu ve beklediği semboller.
        symbols.AddRange(PortfolioItems.Select(p => p.Symbol));
        symbols.AddRange(Alarms.Where(a => !a.IsTriggered).Select(a => a.Symbol));
        symbols.AddRange(_allMarketAssets.Where(a => a.IsFavorite).Select(a => a.Symbol));

        // Öncelik 2: ekrandaki piyasa listesi — tamamı değil, sırayla bir dilim.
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

    /// <summary>Veritabanındaki portföyü, satır nesnelerini yeniden kurmadan senkronlar.</summary>
    private void SyncPortfolioFromDatabase()
    {
        var dbPortfolio = _databaseService.GetPortfolio();

        var toRemove = PortfolioItems.Where(p => dbPortfolio.All(db => db.Id != p.Id)).ToList();
        foreach (var item in toRemove) PortfolioItems.Remove(item);

        foreach (var dbItem in dbPortfolio)
        {
            var existing = PortfolioItems.FirstOrDefault(p => p.Id == dbItem.Id);
            if (existing == null)
            {
                PortfolioItems.Add(dbItem);
            }
            else
            {
                existing.Quantity = dbItem.Quantity;
                existing.AveragePrice = dbItem.AveragePrice;
                existing.DividendIncome = dbItem.DividendIncome;
            }
        }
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
    }

    /// <summary>Önbellekteki fiyatları tüm ekran nesnelerine dağıtır.</summary>
    private void ApplyPrices()
    {
        foreach (var item in _allMarketAssets)
        {
            var quote = _marketDataService.GetQuote(item.Symbol);
            if (quote == null || quote.Price <= 0) continue;

            item.CurrentPrice = quote.Price;
            item.PreviousClose = quote.PreviousClose;
        }

        foreach (var item in PortfolioItems)
        {
            var quote = _marketDataService.GetQuote(item.Symbol);
            if (quote == null || quote.Price <= 0) continue;

            item.CurrentPrice = quote.Price;
            item.PreviousClose = quote.PreviousClose;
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

        foreach (var item in PortfolioItems)
        {
            totalCost += item.AveragePrice * item.Quantity;
            totalValue += item.CurrentPrice * item.Quantity;
            totalDividend += item.DividendIncome;

            // Önceki kapanış bilinmiyorsa günlük değişimi çarpıtmamak için güncel fiyat kullanılır.
            previousValue += (item.PreviousClose > 0 ? item.PreviousClose : item.CurrentPrice) * item.Quantity;
        }

        var totalProfitLoss = (totalValue - totalCost) + totalDividend;
        var totalProfitLossPercentage = totalCost > 0 ? (totalProfitLoss / totalCost) * 100 : 0;

        TotalBalanceText.Text = $"$ {totalValue:N2}";

        TotalProfitLossText.Text = totalProfitLoss >= 0 ? $"+ $ {totalProfitLoss:N2}" : $"- $ {Math.Abs(totalProfitLoss):N2}";
        TotalProfitLossText.Foreground = Brush(totalProfitLoss >= 0 ? "#10B981" : "#EF4444");

        TotalProfitLossPercentageText.Text = $"{totalProfitLossPercentage:+0.00;-0.00;0.00}%";
        TotalProfitLossPercentageText.Foreground = Brush(totalProfitLossPercentage >= 0 ? "#34D399" : "#F87171");

        var dailyChange = totalValue - previousValue;
        var dailyChangePercentage = previousValue > 0 ? (dailyChange / previousValue) * 100 : 0;

        DailyChangeText.Text = previousValue > 0
            ? $"Bugün: {(dailyChange >= 0 ? "+" : "-")}$ {Math.Abs(dailyChange):N2}  ({dailyChangePercentage:+0.00;-0.00;0.00}%)"
            : "Bugün: -";
        DailyChangeText.Foreground = Brush(dailyChange >= 0 ? "#34D399" : "#F87171");
    }

    /// <summary>
    /// Varlık dağılımını günceller: yığılmış oran çubuğu + değer listesi.
    ///
    /// En büyük 5 varlık ayrı ayrı gösterilir, kalanlar "Diğer"e katlanır — hem
    /// doğrulanmış palet 5 slotla sınırlı olduğu için hem de 6'dan fazla dilimde
    /// komşu dilimler birbirine karışmaya başladığı için.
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

        // Çizim sırası = slot sırası. Değere göre yeniden sıralamak, doğrulanmış
        // "bitişik çift" renk ayrışmasını bozardı.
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
                Symbol = "Diğer",
                ColorHex = ChartPalette.Other,
                Name = $"{rest.Count} varlık",
                Value = restValue,
                Share = (double)(restValue / grandTotal) * 100
            });
        }

        SyncAllocationSlices(ordered);
        RebuildAllocationBar();
    }

    /// <summary>
    /// Sembollere kalıcı renk slotu atar. Renk varlığa bağlıdır, sıraya değil:
    /// fiyat değişip dilimler yer değiştirdiğinde bir varlığın rengi değişmez.
    /// </summary>
    private void AssignColorSlots(List<string> symbols)
    {
        // Artık görünmeyen sembollerin slotlarını serbest bırak.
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

    /// <summary>Liste satırlarını yerinde günceller; her turda baştan kurup titretmez.</summary>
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
    /// Oran çubuğunu kurar. Dilim sayısı değişmediyse yalnızca sütun genişlikleri
    /// güncellenir, böylece çubuk her turda yeniden çizilip titremez.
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

                // Dilimler arası 2px zemin boşluğu; uçlar 4px yuvarlatılır.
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
            // Payı sıfıra çok yakın dilimler de görünür kalsın diye asgari bir ağırlık.
            var weight = Math.Max(AllocationSlices[i].Share, 0.6);
            AllocationBar.ColumnDefinitions[i].Width = new GridLength(weight, GridUnitType.Star);

            if (AllocationBar.Children[i] is Border border)
            {
                border.Background = Brush(AllocationSlices[i].ColorHex);
                border.ToolTip = $"{AllocationSlices[i].Symbol} — {AllocationSlices[i].ValueFormatted} ({AllocationSlices[i].ShareFormatted})";
            }
        }
    }

    /// <summary>Verinin ne kadar taze olduğunu ve bağlantı durumunu kenar çubuğunda gösterir.</summary>
    private void UpdateStatusBar()
    {
        var last = _marketDataService.LastSuccessfulUpdate;
        var error = _marketDataService.LastError ?? _catalogService.LoadWarning;

        if (last == DateTime.MinValue)
        {
            ConnectionStatusText.Text = _marketDataService.LastError == null ? "⚪ Veri bekleniyor..." : "🔴 Veri alınamadı";
            ConnectionStatusText.Foreground = Brush(_marketDataService.LastError == null ? "#94A3B8" : "#F87171");
            LastUpdateText.Text = error ?? "İlk fiyatlar yükleniyor.";
        }
        else
        {
            var age = DateTime.Now - last;
            // Arka arkaya iki tur kaçırıldıysa veri artık "canlı" sayılmaz.
            var isLive = _marketDataService.LastError == null && age < RefreshInterval + RefreshInterval;

            ConnectionStatusText.Text = isLive ? "🟢 Canlı veri" : "🟡 Veri gecikmeli";
            ConnectionStatusText.Foreground = Brush(isLive ? "#34D399" : "#FBBF24");
            LastUpdateText.Text = error ?? $"Son güncelleme: {last:HH:mm:ss} ({FormatAge(age)})";
        }

        var rate = _marketDataService.UsdTryRate;
        UsdTryText.Text = rate > 0 ? $"USD/TRY: {rate:N4}" : "USD/TRY: -";
    }

    private static string FormatAge(TimeSpan age) => age.TotalSeconds switch
    {
        < 5 => "az önce",
        < 60 => $"{(int)age.TotalSeconds} sn önce",
        < 3600 => $"{(int)age.TotalMinutes} dk önce",
        _ => $"{(int)age.TotalHours} sa önce"
    };

    /// <summary>
    /// Alarmları önbellekteki fiyatlarla kontrol eder; sembol başına ayrı istek atmaz.
    /// Aynı turda tetiklenen tüm alarmlar tek bir uyarıda toplanır.
    /// </summary>
    private void CheckAlarms()
    {
        if (_alarmDialogOpen) return;

        var triggered = new List<(AlarmItem Alarm, decimal Price)>();

        foreach (var alarm in Alarms.Where(a => !a.IsTriggered))
        {
            if (!_marketDataService.TryGetPrice(alarm.Symbol, out var price)) continue;
            if (price < alarm.TargetPrice) continue;

            _databaseService.MarkAlarmTriggered(alarm.Id);
            alarm.IsTriggered = true;
            triggered.Add((alarm, price));
        }

        if (triggered.Count == 0) return;

        var lines = triggered.Select(t =>
            $"• {t.Alarm.Symbol} hedefe ulaştı — hedef $ {t.Alarm.TargetPrice:N2}, güncel $ {PriceFormat.Money(t.Price)}");

        _alarmDialogOpen = true;
        try
        {
            MessageBox.Show(
                "🔔 ALARM TETİKLENDİ!\n\n" + string.Join("\n", lines),
                "Fiyat Alarmı", MessageBoxButton.OK, MessageBoxImage.Information);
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

    // --- Gezinme ----------------------------------------------------------

    private void NavPortfolio_Click(object sender, RoutedEventArgs e)
    {
        PortfolioView.Visibility = Visibility.Visible;
        PricesView.Visibility = Visibility.Collapsed;
        AlarmsView.Visibility = Visibility.Collapsed;
        SetActiveNav(NavPortfolio);
    }

    private async void NavPrices_Click(object sender, RoutedEventArgs e)
    {
        PortfolioView.Visibility = Visibility.Collapsed;
        PricesView.Visibility = Visibility.Visible;
        AlarmsView.Visibility = Visibility.Collapsed;
        SetActiveNav(NavPrices);

        // Sekmeye geçince listedeki fiyatların gelmesini bekletme.
        await RefreshAsync(includeMarketList: true);
    }

    private void NavAlarms_Click(object sender, RoutedEventArgs e)
    {
        PortfolioView.Visibility = Visibility.Collapsed;
        PricesView.Visibility = Visibility.Collapsed;
        AlarmsView.Visibility = Visibility.Visible;
        SetActiveNav(NavAlarms);
    }

    private void SetActiveNav(Button active)
    {
        foreach (var button in new[] { NavPortfolio, NavPrices, NavAlarms })
        {
            var isActive = ReferenceEquals(button, active);
            button.Background = isActive ? Brush("#334155") : Brushes.Transparent;
            button.Foreground = isActive ? Brushes.White : Brush("#94A3B8");
        }
    }

    // --- Kullanıcı işlemleri ---------------------------------------------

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
            if (MessageBox.Show($"{item.Symbol} isimli varlığı silmek istediğinize emin misiniz?", "İşlemi Sil", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                _databaseService.DeletePortfolioItem(item.Id);
                await RefreshAsync();
            }
        }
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
            if (MessageBox.Show($"{item.Symbol} için kurulan alarmı silmek istediğinize emin misiniz?", "Alarmı Sil", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                _databaseService.DeleteAlarm(item.Id);
                await RefreshAsync();
            }
        }
    }
}
