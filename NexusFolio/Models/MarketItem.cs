using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NexusFolio.Models;

public class MarketItem : INotifyPropertyChanged
{
    public string Symbol { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;

    /// <summary>Unit shown before the price. "$", or empty for indices and currency pairs.</summary>
    public string Unit { get; set; } = "$";

    /// <summary>Precomputed text used when matching against the search box.</summary>
    public string SearchText => $"{Symbol} {Name} {Category}";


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
                NotifyDailyChange();
            }
        }
    }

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
                NotifyDailyChange();
            }
        }
    }

    /// <summary>
    /// Set when a completed pass asked the price service for this symbol and it had
    /// nothing to give.
    ///
    /// The catalog is priced in rotation — sixty symbols a pass out of nearly a
    /// thousand — so an empty price column means either "not its turn yet" or "there
    /// is no feed for this one, ever". Those looked identical, which made an entire
    /// class of asset silently unusable: you could star it, add it to a portfolio and
    /// wait indefinitely for a price that was never coming.
    /// </summary>
    private bool _isPriceUnavailable;
    public bool IsPriceUnavailable
    {
        get => _isPriceUnavailable;
        set
        {
            if (_isPriceUnavailable == value) return;
            _isPriceUnavailable = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAwaitingPrice));
            OnPropertyChanged(nameof(CurrentPriceFormatted));
            OnPropertyChanged(nameof(StatusTooltip));
        }
    }

    public bool HasPrice => CurrentPrice > 0;

    /// <summary>Requested but not answered yet — the rotation has not reached it.</summary>
    public bool IsAwaitingPrice => !HasPrice && !IsPriceUnavailable;

    private int _priceDelayMinutes;

    /// <summary>
    /// How far behind the source's price is, in minutes. See
    /// <see cref="PortfolioItem.PriceDelayMinutes"/> for why this is not zero
    /// everywhere: Borsa Istanbul arrives around half an hour late while crypto and
    /// US equities are live.
    /// </summary>
    public int PriceDelayMinutes
    {
        get => _priceDelayMinutes;
        set
        {
            if (_priceDelayMinutes == value) return;
            _priceDelayMinutes = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsPriceDelayed));
            OnPropertyChanged(nameof(PriceDelayNote));
            OnPropertyChanged(nameof(StatusTooltip));
        }
    }

    public bool IsPriceDelayed => HasPrice && PriceDelayMinutes >= PortfolioItem.DelayWorthMentioning;

    public string PriceDelayNote => IsPriceDelayed ? $"{PriceDelayMinutes}m" : string.Empty;

    public string StatusTooltip => IsPriceUnavailable
        ? "No price feed for this symbol. It cannot be valued automatically — held in a " +
          "portfolio it has to be priced by hand."
        : IsPriceDelayed
            ? $"The source last traded this {PriceDelayMinutes} minutes ago. Borsa Istanbul " +
              "arrives delayed; your broker's screen will be ahead of this one."
            : HasPrice
                ? "Live price."
                : "Waiting its turn in the price rotation. Search for it to fetch it straight away.";

    public string CurrentPriceFormatted =>
        IsPriceUnavailable && !HasPrice
            ? "no feed"
            : CurrentPrice <= 0
                ? "-"
                : $"{Unit}{(Unit.Length > 0 ? " " : "")}{PriceFormat.Money(CurrentPrice)}";

    public decimal DailyChangePercentage =>
        PreviousClose > 0 ? (CurrentPrice - PreviousClose) / PreviousClose * 100 : 0;

    public string DailyChangeFormatted =>
        PreviousClose > 0 ? $"{DailyChangePercentage:+0.00;-0.00;0.00}%" : "-";

    /// <summary>
    /// Direction as a shape, not only as a colour. Red and green alone leave the
    /// eight percent of men who cannot separate them reading an unlabelled colour.
    /// </summary>
    public string DailyChangeArrow =>
        PreviousClose <= 0 ? string.Empty : DailyChangePercentage >= 0 ? "▲" : "▼";

    public string DailyChangeColor =>
        PreviousClose <= 0 ? "#64748B" : DailyChangePercentage >= 0 ? "#34D399" : "#F87171";

    private void NotifyDailyChange()
    {
        OnPropertyChanged(nameof(HasPrice));
        OnPropertyChanged(nameof(IsAwaitingPrice));
        OnPropertyChanged(nameof(StatusTooltip));
        OnPropertyChanged(nameof(DailyChangePercentage));
        OnPropertyChanged(nameof(DailyChangeFormatted));
        OnPropertyChanged(nameof(DailyChangeArrow));
        OnPropertyChanged(nameof(DailyChangeColor));
    }

    private bool _isFavorite;
    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite != value)
            {
                _isFavorite = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FavoriteIcon));
                OnPropertyChanged(nameof(FavoriteColor));
            }
        }
    }

    public string FavoriteIcon => IsFavorite ? "★" : "☆";
    public string FavoriteColor => IsFavorite ? "#FBBF24" : "#64748B";

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
