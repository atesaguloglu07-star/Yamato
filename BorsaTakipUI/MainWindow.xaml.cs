using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BorsaTakipUI.Models;
using BorsaTakipUI.Services;

namespace BorsaTakipUI;

public partial class MainWindow : Window
{
    private readonly DatabaseService _databaseService;
    private readonly MarketDataService _marketDataService;
    private readonly DispatcherTimer _refreshTimer;
    
    public ObservableCollection<MarketItem> MarketItems { get; set; } = new();
    
    private readonly List<MarketItem> _allMarketAssets = new()
    {
        // Kriptolar
        new MarketItem { Symbol = "BTC-USD", Name = "Bitcoin", Category = "Kripto" },
        new MarketItem { Symbol = "ETH-USD", Name = "Ethereum", Category = "Kripto" },
        new MarketItem { Symbol = "BNB-USD", Name = "Binance Coin", Category = "Kripto" },
        new MarketItem { Symbol = "SOL-USD", Name = "Solana", Category = "Kripto" },
        new MarketItem { Symbol = "XRP-USD", Name = "XRP", Category = "Kripto" },
        
        // BIST 100
        new MarketItem { Symbol = "THYAO.IS", Name = "Türk Hava Yolları", Category = "BİST 100" },
        new MarketItem { Symbol = "ASELS.IS", Name = "Aselsan", Category = "BİST 100" },
        new MarketItem { Symbol = "KCHOL.IS", Name = "Koç Holding", Category = "BİST 100" },
        new MarketItem { Symbol = "TUPRS.IS", Name = "Tüpraş", Category = "BİST 100" },
        new MarketItem { Symbol = "GARAN.IS", Name = "Garanti BBVA", Category = "BİST 100" },
        new MarketItem { Symbol = "ISCTR.IS", Name = "İş Bankası", Category = "BİST 100" },
        new MarketItem { Symbol = "AKBNK.IS", Name = "Akbank", Category = "BİST 100" },
        new MarketItem { Symbol = "EREGL.IS", Name = "Erdemir", Category = "BİST 100" },
        new MarketItem { Symbol = "BIMAS.IS", Name = "BİM Birleşik Mağazalar", Category = "BİST 100" },
        
        // ABD Hisseleri
        new MarketItem { Symbol = "AAPL", Name = "Apple", Category = "ABD Hisseleri" },
        new MarketItem { Symbol = "MSFT", Name = "Microsoft", Category = "ABD Hisseleri" },
        new MarketItem { Symbol = "GOOGL", Name = "Alphabet", Category = "ABD Hisseleri" },
        new MarketItem { Symbol = "AMZN", Name = "Amazon", Category = "ABD Hisseleri" },
        new MarketItem { Symbol = "TSLA", Name = "Tesla", Category = "ABD Hisseleri" },
        new MarketItem { Symbol = "NVDA", Name = "NVIDIA", Category = "ABD Hisseleri" },
        new MarketItem { Symbol = "META", Name = "Meta", Category = "ABD Hisseleri" },
        
        // Emtialar
        new MarketItem { Symbol = "GC=F", Name = "Altın (Gold)", Category = "Emtia (Maden)" },
        new MarketItem { Symbol = "SI=F", Name = "Gümüş (Silver)", Category = "Emtia (Maden)" },
        new MarketItem { Symbol = "HG=F", Name = "Bakır (Copper)", Category = "Emtia (Maden)" }
    };

    public MainWindow()
    {
        InitializeComponent();
        _databaseService = new DatabaseService();
        _marketDataService = new MarketDataService();
        
        // Update interval 2 seconds for real-time feel
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _refreshTimer.Tick += async (s, e) => await LoadDataAsync();

        PricesGrid.ItemsSource = MarketItems;
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _databaseService.InitializeDatabase();
        LoadFavorites();
        SortMarketItems();
        await LoadDataAsync();
        _refreshTimer.Start();
    }

    private void LoadFavorites()
    {
        var favs = _databaseService.GetFavorites();
        foreach (var item in _allMarketAssets)
        {
            item.IsFavorite = favs.Contains(item.Symbol);
        }
    }

    private void SortMarketItems()
    {
        MarketItems.Clear();
        // Beğenilenler en üstte
        var sorted = _allMarketAssets
            .OrderByDescending(x => x.IsFavorite)
            .ThenBy(x => x.Category)
            .ThenBy(x => x.Name);
            
        foreach(var item in sorted)
        {
            MarketItems.Add(item);
        }
    }

    private async Task LoadDataAsync()
    {
        var portfolio = _databaseService.GetPortfolio();

        var pTasks = portfolio.Select(async item => 
        {
            item.CurrentPrice = await _marketDataService.GetCurrentPriceAsync(item.Symbol);
        }).ToList();
        
        var mSymbols = _allMarketAssets.Select(x => x.Symbol).ToList();
        var mTask = _marketDataService.GetBulkPricesAsync(mSymbols);

        // Fetch both portfolio prices and bulk market prices in parallel
        await Task.WhenAll(Task.WhenAll(pTasks), mTask);
        
        var bulkPrices = mTask.Result;
        foreach (var mItem in _allMarketAssets)
        {
            if (bulkPrices.TryGetValue(mItem.Symbol, out var price))
            {
                mItem.CurrentPrice = price;
            }
        }

        decimal totalCost = 0;
        decimal totalValue = 0;

        foreach (var item in portfolio)
        {
            totalCost += item.AveragePrice * item.Quantity;
            totalValue += item.CurrentPrice * item.Quantity;
        }

        PortfolioDataGrid.ItemsSource = portfolio;

        decimal totalProfitLoss = totalValue - totalCost;
        decimal totalProfitLossPercentage = totalCost > 0 ? (totalProfitLoss / totalCost) * 100 : 0;

        TotalBalanceText.Text = $"$ {totalValue:N2}";
        
        DailyProfitLossText.Text = totalProfitLoss >= 0 ? $"+ $ {totalProfitLoss:N2}" : $"- $ {Math.Abs(totalProfitLoss):N2}";
        DailyProfitLossText.Foreground = new SolidColorBrush(totalProfitLoss >= 0 ? (Color)ColorConverter.ConvertFromString("#10B981") : (Color)ColorConverter.ConvertFromString("#EF4444"));

        DailyProfitLossPercentageText.Text = totalProfitLossPercentage >= 0 ? $"+{totalProfitLossPercentage:F2}%" : $"{totalProfitLossPercentage:F2}%";
        DailyProfitLossPercentageText.Foreground = new SolidColorBrush(totalProfitLossPercentage >= 0 ? (Color)ColorConverter.ConvertFromString("#34D399") : (Color)ColorConverter.ConvertFromString("#F87171"));
    }

    private void NavPortfolio_Click(object sender, RoutedEventArgs e)
    {
        PortfolioView.Visibility = Visibility.Visible;
        PricesView.Visibility = Visibility.Collapsed;
        NavPortfolio.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155"));
        NavPortfolio.Foreground = Brushes.White;
        NavPrices.Background = Brushes.Transparent;
        NavPrices.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8"));
    }

    private void NavPrices_Click(object sender, RoutedEventArgs e)
    {
        PortfolioView.Visibility = Visibility.Collapsed;
        PricesView.Visibility = Visibility.Visible;
        NavPrices.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#334155"));
        NavPrices.Foreground = Brushes.White;
        NavPortfolio.Background = Brushes.Transparent;
        NavPortfolio.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#94A3B8"));
    }

    private void FavoriteToggle_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is MarketItem item)
        {
            item.IsFavorite = !item.IsFavorite;
            if (item.IsFavorite) _databaseService.AddFavorite(item.Symbol);
            else _databaseService.RemoveFavorite(item.Symbol);
            
            SortMarketItems();
        }
    }

    private async void AddNewTransaction_Click(object sender, RoutedEventArgs e)
    {
        var addWindow = new AddTransactionWindow { Owner = this };
        if (addWindow.ShowDialog() == true)
        {
            _databaseService.AddPortfolioItem(addWindow.NewItem);
            await LoadDataAsync();
        }
    }

    private async void DeleteTransaction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is PortfolioItem item)
        {
            if (MessageBox.Show($"{item.Symbol} isimli varlığı silmek istediğinize emin misiniz?", "İşlemi Sil", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                _databaseService.DeletePortfolioItem(item.Id);
                await LoadDataAsync();
            }
        }
    }
}