using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NexusFolio.Models;

/// <summary>A single slice of the allocation bar (and its row in the list below it).</summary>
public class AllocationSlice : INotifyPropertyChanged
{
    public string Symbol { get; init; } = string.Empty;
    public string ColorHex { get; init; } = ChartPalette.Other;

    private string _name = string.Empty;
    public string Name
    {
        get => _name;
        set { if (_name != value) { _name = value; OnPropertyChanged(); } }
    }

    private decimal _value;
    public decimal Value
    {
        get => _value;
        set
        {
            if (_value != value)
            {
                _value = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ValueFormatted));
            }
        }
    }

    private double _share;
    /// <summary>Share of the portfolio, as a percentage (0–100).</summary>
    public double Share
    {
        get => _share;
        set
        {
            if (_share != value)
            {
                _share = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShareFormatted));
            }
        }
    }

    public string ValueFormatted => $"$ {Value:N2}";
    public string ShareFormatted => $"{Share:N1}%";

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
