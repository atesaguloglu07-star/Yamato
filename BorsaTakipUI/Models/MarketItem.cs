using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace BorsaTakipUI.Models;

public class MarketItem : INotifyPropertyChanged
{
    public string Symbol { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;

    /// <summary>Fiyatın önüne yazılacak birim. "$" ya da endeks/parite için boş.</summary>
    public string Unit { get; set; } = "$";

    /// <summary>Arama kutusuyla eşleştirmede kullanılan önceden hesaplanmış metin.</summary>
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

    public string CurrentPriceFormatted =>
        CurrentPrice <= 0 ? "-" : $"{Unit}{(Unit.Length > 0 ? " " : "")}{PriceFormat.Money(CurrentPrice)}";

    public decimal DailyChangePercentage =>
        PreviousClose > 0 ? (CurrentPrice - PreviousClose) / PreviousClose * 100 : 0;

    public string DailyChangeFormatted =>
        PreviousClose > 0 ? $"{DailyChangePercentage:+0.00;-0.00;0.00}%" : "-";

    public string DailyChangeColor =>
        PreviousClose <= 0 ? "#64748B" : DailyChangePercentage >= 0 ? "#34D399" : "#F87171";

    private void NotifyDailyChange()
    {
        OnPropertyChanged(nameof(DailyChangePercentage));
        OnPropertyChanged(nameof(DailyChangeFormatted));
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
