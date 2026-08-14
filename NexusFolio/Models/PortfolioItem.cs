using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NexusFolio.Models;

public class PortfolioItem : INotifyPropertyChanged
{
    public int Id { get; set; }
    public string Symbol { get; set; } = string.Empty;

    private string _companyName = string.Empty;
    public string CompanyName
    {
        get => _companyName;
        set { if (_companyName != value) { _companyName = value; OnPropertyChanged(); } }
    }

    private decimal _quantity;

    /// <summary>
    /// The amount held. NOT an integer: 0.0025 BTC or 1.234567 fund units have to
    /// be enterable. This number stays fixed while prices move, which is why it is
    /// the portfolio's primary data — "how much did I spend" is derived from it.
    ///
    /// Raises change notifications because a sale or an edit alters it while the row
    /// is on screen. Without them the table kept showing the old quantity until the
    /// app was restarted, even though the database was already correct.
    /// </summary>
    public decimal Quantity
    {
        get => _quantity;
        set
        {
            if (_quantity == value) return;
            _quantity = value;
            OnPropertyChanged();
            NotifyValueChanged();
        }
    }

    /// <summary>Quantity as shown in the table: 3 shares render "3", 0.0025 BTC renders "0.0025".</summary>
    public string QuantityFormatted => PriceFormat.Quantity(Quantity);

    /// <summary>Cost of the position — the "how much did I spend" figure.</summary>
    public decimal TotalCost => AveragePrice * Quantity;

    private decimal _averagePrice;
    public decimal AveragePrice
    {
        get => _averagePrice;
        set
        {
            if (_averagePrice == value) return;
            _averagePrice = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AveragePriceFormatted));
            NotifyValueChanged();
        }
    }

    private DateTime _purchaseDate = DateTime.Now;
    public DateTime PurchaseDate
    {
        get => _purchaseDate;
        set { if (_purchaseDate != value) { _purchaseDate = value; OnPropertyChanged(); } }
    }

    /// <summary>
    /// Everything on the row that depends on quantity or cost. Editing a position or
    /// selling part of it changes these while the row is visible.
    /// </summary>
    private void NotifyValueChanged()
    {
        OnPropertyChanged(nameof(QuantityFormatted));
        OnPropertyChanged(nameof(TotalCost));
        OnPropertyChanged(nameof(ProfitLoss));
        OnPropertyChanged(nameof(ProfitLossPercentage));
        OnPropertyChanged(nameof(ProfitLossFormatted));
        OnPropertyChanged(nameof(ProfitLossPercentageFormatted));
        OnPropertyChanged(nameof(ProfitLossColor));
        OnPropertyChanged(nameof(ProfitLossBgColor));
    }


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

    /// <summary>
    /// The group this purchase belongs to. Several purchases of one asset are shown
    /// under a single summary, so the table answers "how much do I hold in total"
    /// without losing what each individual purchase cost.
    /// </summary>
    public PositionGroup? Group { get; set; }

    /// <summary>How long this particular purchase has been held.</summary>
    public int HoldingDays => Math.Max(0, (DateTime.Now.Date - PurchaseDate.Date).Days);

    /// <summary>
    /// Return scaled to a year. Withheld under a week: annualising a couple of days
    /// of movement produces impressive figures that mean nothing.
    /// </summary>
    public decimal? AnnualizedReturn
    {
        get
        {
            var cost = AveragePrice * Quantity;
            if (HoldingDays < 7 || cost <= 0) return null;
            return ProfitLossPercentage * 365m / HoldingDays;
        }
    }

    public string HoldingLabel => HoldingDays switch
    {
        0 => "today",
        1 => "1 day",
        _ => $"{HoldingDays} days"
    };

    public string AnnualizedLabel =>
        AnnualizedReturn is { } annual ? $"{annual:+0.0;-0.0;0.0}%/yr" : "—";

    // Dividend income
    private decimal _dividendIncome;
    public decimal DividendIncome
    {
        get => _dividendIncome;
        set
        {
            if (_dividendIncome == value) return;
            _dividendIncome = value;
            OnPropertyChanged();
            NotifyValueChanged();
        }
    }
    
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
