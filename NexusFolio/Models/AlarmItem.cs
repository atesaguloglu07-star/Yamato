using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NexusFolio.Models;

public class AlarmItem : INotifyPropertyChanged
{
    public int Id { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public decimal TargetPrice { get; set; }

    /// <summary>
    /// Which way the price has to move to fire this alert.
    ///
    /// Alerts used to fire only on the way up, which quietly made half of them
    /// impossible: "tell me if gold drops below 130" could not be expressed at all.
    /// Stored as an integer so an older database upgrades to "above" by default,
    /// matching how existing alerts already behaved.
    /// </summary>
    public bool TriggerBelow { get; set; }

    public string DirectionLabel => TriggerBelow ? "falls below" : "rises above";
    public string DirectionIcon => TriggerBelow ? "▼" : "▲";
    public string DirectionColor => TriggerBelow ? "#F87171" : "#34D399";

    /// <summary>Has the price reached the level this alert is watching for?</summary>
    public bool IsReached(decimal price) =>
        price > 0 && (TriggerBelow ? price <= TargetPrice : price >= TargetPrice);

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

    // Current price (USD) from the bulk refresh. No separate request is made for alarms.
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

    public string StatusText => IsTriggered ? "✅ Triggered" : "⏳ Waiting";
    public string StatusColor => IsTriggered ? "#10B981" : "#94A3B8";

    /// <summary>How far the current price sits from the target, as a percentage.</summary>
    public decimal DistancePercentage =>
        TargetPrice > 0 && CurrentPrice > 0 ? (CurrentPrice - TargetPrice) / TargetPrice * 100 : 0;

    /// <summary>
    /// The price the alert was set from, when it was set as a percentage move.
    ///
    /// The alert itself still fires on a fixed level — a percentage that re-anchored
    /// to the live price every pass could never trigger, because the price is always
    /// 0% away from itself. This records where the level came from, so "$ 99,750"
    /// can still read as "5% below the $ 105,000 it was at" six weeks later.
    ///
    /// 0 for an alert set as a plain price.
    /// </summary>
    public decimal BasePrice { get; set; }

    public bool IsPercentage => BasePrice > 0;

    /// <summary>The move that was asked for, as a percentage of the price at the time.</summary>
    public decimal PercentageMove =>
        BasePrice > 0 ? (TargetPrice - BasePrice) / BasePrice * 100 : 0;

    /// <summary>Description of what this alert is waiting for.</summary>
    public string ConditionText => IsPercentage
        ? $"{DirectionIcon} {Math.Abs(PercentageMove):N1}% {(TriggerBelow ? "below" : "above")} " +
          $"$ {PriceFormat.Money(BasePrice)}"
        : $"{DirectionIcon} {DirectionLabel} $ {PriceFormat.Money(TargetPrice)}";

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
