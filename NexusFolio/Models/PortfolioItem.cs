using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NexusFolio.Models;

public class PortfolioItem : INotifyPropertyChanged
{
    public int Id { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    /// <summary>
    /// The amount held. NOT an integer: 0.0025 BTC or 1.234567 fund units have to
    /// be enterable. This number stays fixed while prices move, which is why it is
    /// the portfolio's primary data — "how much did I spend" is derived from it.
    /// </summary>
    public decimal Quantity { get; set; }

    /// <summary>Quantity as shown in the table: 3 shares render "3", 0.0025 BTC renders "0.0025".</summary>
    public string QuantityFormatted => PriceFormat.Quantity(Quantity);

    /// <summary>Cost of the position — the "how much did I spend" figure.</summary>
    public decimal TotalCost => AveragePrice * Quantity;
    public decimal AveragePrice { get; set; }
    public DateTime PurchaseDate { get; set; } = DateTime.Now;
    
    private decimal _currentPrice;
    public decimal CurrentPrice
    {
        get => _currentPrice;
        set
        {
            if (_currentPrice != value)
            {
                _currentPrice = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CurrentPriceFormatted));
                OnPropertyChanged(nameof(ProfitLoss));
                OnPropertyChanged(nameof(ProfitLossPercentage));
                OnPropertyChanged(nameof(ProfitLossFormatted));
                OnPropertyChanged(nameof(ProfitLossPercentageFormatted));
                OnPropertyChanged(nameof(ProfitLossColor));
                OnPropertyChanged(nameof(ProfitLossBgColor));
                OnPropertyChanged(nameof(DailyChangePercentage));
                OnPropertyChanged(nameof(DailyChangeFormatted));
                OnPropertyChanged(nameof(DailyChangeColor));
            }
        }
    }
    
    // Previous close (USD). Kept so the daily change can be calculated.
    private decimal _previousClose;
    public decimal PreviousClose
    {
        get => _previousClose;
        set
        {
            if (_previousClose != value)
            {
                _previousClose = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DailyChangePercentage));
                OnPropertyChanged(nameof(DailyChangeFormatted));
                OnPropertyChanged(nameof(DailyChangeColor));
            }
        }
    }

    public decimal DailyChangePercentage =>
        PreviousClose > 0 ? (CurrentPrice - PreviousClose) / PreviousClose * 100 : 0;

    public string DailyChangeFormatted =>
        PreviousClose > 0 ? $"{DailyChangePercentage:+0.00;-0.00;0.00}%" : "-";

    public string DailyChangeColor =>
        PreviousClose <= 0 ? "#64748B" : DailyChangePercentage >= 0 ? "#34D399" : "#F87171";

    /// <summary>
    /// True when the price is entered by hand instead of fetched.
    ///
    /// Turkish mutual funds (TEFAS: AFA, YAY, IPJ...) are not on Yahoo, and TEFAS
    /// itself blocks automated access. Rather than leave those holdings out of the
    /// portfolio, the price is supplied by the user. Rows marked this way are never
    /// sent to the data source — which also means a fund code can never be matched
    /// against an unrelated stock that happens to share it.
    /// </summary>
    public bool IsManualPrice { get; set; }

    private decimal _manualPrice;

    /// <summary>The hand-entered price, in USD. Only meaningful when <see cref="IsManualPrice"/>.</summary>
    public decimal ManualPrice
    {
        get => _manualPrice;
        set
        {
            if (_manualPrice != value)
            {
                _manualPrice = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PriceSourceLabel));
            }
        }
    }

    /// <summary>Marks hand-entered rows in the table so their price is not mistaken for live.</summary>
    public string PriceSourceLabel => IsManualPrice ? "manual" : string.Empty;

    // Dividend income
    public decimal DividendIncome { get; set; } = 0;
    
    public decimal ProfitLoss => ((CurrentPrice - AveragePrice) * Quantity) + DividendIncome;
    public decimal ProfitLossPercentage => (AveragePrice * Quantity) > 0 ? (ProfitLoss / (AveragePrice * Quantity)) * 100 : 0;
    
    // UI Helpers
    public string CurrentPriceFormatted => CurrentPrice <= 0 ? "-" : $"$ {PriceFormat.Money(CurrentPrice)}";
    public string AveragePriceFormatted => $"$ {PriceFormat.Money(AveragePrice)}";

    public string ProfitLossFormatted => ProfitLoss >= 0 ? $"+$ {ProfitLoss:N2}" : $"-$ {Math.Abs(ProfitLoss):N2}";
    public string ProfitLossPercentageFormatted => ProfitLossPercentage >= 0 ? $"+{ProfitLossPercentage:F2}%" : $"{ProfitLossPercentage:F2}%";
    public string ProfitLossColor => ProfitLoss >= 0 ? "#10B981" : "#EF4444";
    public string ProfitLossBgColor => ProfitLoss >= 0 ? "#064E3B" : "#7F1D1D";

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
