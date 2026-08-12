using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace BorsaTakipUI.Models;

public class AlarmItem : INotifyPropertyChanged
{
    public int Id { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public decimal TargetPrice { get; set; }

    private bool _isTriggered;
    public bool IsTriggered
    {
        get => _isTriggered;
        set
        {
            if (_isTriggered != value)
            {
                _isTriggered = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusColor));
            }
        }
    }

    // Toplu güncellemeden gelen güncel fiyat (USD). Alarm için ayrıca istek atılmaz.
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
                OnPropertyChanged(nameof(DistanceFormatted));
                OnPropertyChanged(nameof(DistanceColor));
            }
        }
    }

    public string StatusText => IsTriggered ? "✅ Tetiklendi" : "⏳ Bekliyor";
    public string StatusColor => IsTriggered ? "#10B981" : "#94A3B8";

    /// <summary>Güncel fiyatın hedefe göre yüzdesel uzaklığı.</summary>
    public decimal DistancePercentage =>
        TargetPrice > 0 && CurrentPrice > 0 ? (CurrentPrice - TargetPrice) / TargetPrice * 100 : 0;

    public string DistanceFormatted =>
        TargetPrice > 0 && CurrentPrice > 0 ? $"{DistancePercentage:+0.00;-0.00;0.00}%" : "-";

    public string DistanceColor =>
        CurrentPrice <= 0 ? "#64748B" : DistancePercentage >= 0 ? "#34D399" : "#F87171";

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
