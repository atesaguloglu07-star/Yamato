using System;
using System.Windows;
using System.Windows.Controls;
using NexusFolio.Models;
using NexusFolio.Services;

namespace NexusFolio;

public partial class AddAlarmWindow : Window
{
    private readonly MarketDataService? _marketData;

    public AlarmItem? NewAlarm { get; private set; }

    public AddAlarmWindow() : this(string.Empty, null)
    {
    }

    /// <param name="marketData">
    /// Used to price the symbol so a percentage can be turned into a level. Without
    /// it the percentage option is switched off rather than left to guess.
    /// </param>
    public AddAlarmWindow(string defaultSymbol, MarketDataService? marketData = null)
    {
        InitializeComponent();

        _marketData = marketData;
        SymbolText.Text = defaultSymbol;

        if (_marketData == null)
        {
            ModePercent.IsEnabled = false;
            ModePercent.ToolTip = "Prices are not available, so a percentage cannot be turned into a level.";
        }

        UpdateLivePrice();
    }

    /// <summary>The last known price for the symbol typed in, or 0.</summary>
    private decimal LivePrice =>
        _marketData != null && _marketData.TryGetPrice(SymbolText.Text.Trim().ToUpperInvariant(), out var price)
            ? price
            : 0m;

    private bool IsPercentMode => ModePercent.IsChecked.GetValueOrDefault();

    private void SymbolText_TextChanged(object sender, TextChangedEventArgs e) => UpdateLivePrice();

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        // Fires during InitializeComponent, before the fields exist.
        if (TargetLabel == null) return;

        TargetLabel.Text = IsPercentMode ? "Move (%)" : "Target Price ($)";
        TargetPriceText.Text = string.Empty;
        UpdateResolved();
    }

    private void TargetPriceText_TextChanged(object sender, TextChangedEventArgs e) => UpdateResolved();

    private void UpdateLivePrice()
    {
        // Guard: TextChanged fires while the constructor is still running.
        if (LivePriceText == null) return;

        var price = LivePrice;

        LivePriceText.Text = price > 0
            ? $"Currently $ {PriceFormat.Money(price)}"
            : _marketData == null
                ? string.Empty
                : "No price yet for this symbol — a percentage cannot be worked out from it.";

        UpdateResolved();
    }

    /// <summary>
    /// Shows the level a percentage works out to, before it is saved.
    ///
    /// The alert is stored as a fixed level either way, so this is not a preview of
    /// something that might change — it is the number that will be recorded, shown
    /// while there is still a chance to notice it is wrong.
    /// </summary>
    private void UpdateResolved()
    {
        if (ResolvedText == null) return;

        ResolvedText.Text = string.Empty;

        if (!IsPercentMode) return;
        if (!NumberInput.TryParse(TargetPriceText.Text, out var move) || move <= 0) return;

        var price = LivePrice;
        if (price <= 0) return;

        var below = DirectionBelow.IsChecked.GetValueOrDefault();
        var target = TargetFor(price, move, below);

        ResolvedText.Text = below
            ? $"{move:N1}% below $ {PriceFormat.Money(price)} is $ {PriceFormat.Money(target)}."
            : $"{move:N1}% above $ {PriceFormat.Money(price)} is $ {PriceFormat.Money(target)}.";
    }

    /// <summary>The level a percentage move away from a price lands on.</summary>
    internal static decimal TargetFor(decimal price, decimal movePercent, bool below) =>
        below
            ? price * (1m - movePercent / 100m)
            : price * (1m + movePercent / 100m);

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SymbolText.Text))
        {
            ErrorText.Text = "Enter a symbol.";
            return;
        }

        // NumberInput rather than decimal.TryParse: the value must accept both
        // "1234.56" and "1234,56", exactly like the transaction dialog.
        if (!NumberInput.TryParse(TargetPriceText.Text, out var entered) || entered <= 0)
        {
            ErrorText.Text = IsPercentMode
                ? "Enter a percentage greater than 0."
                : "Enter a target price greater than 0.";
            return;
        }

        var below = DirectionBelow.IsChecked.GetValueOrDefault();
        var target = entered;
        var basePrice = 0m;

        if (IsPercentMode)
        {
            var price = LivePrice;

            if (price <= 0)
            {
                ErrorText.Text = "There is no price for this symbol yet, so a percentage cannot be " +
                                 "turned into a level. Enter a target price instead.";
                return;
            }

            if (entered >= 100 && below)
            {
                // 100% below is zero, and more than that is negative — a level no
                // price can reach, so the alert would never fire.
                ErrorText.Text = "A fall of 100% or more would put the target at or below zero.";
                return;
            }

            target = TargetFor(price, entered, below);
            basePrice = price;
        }

        NewAlarm = new AlarmItem
        {
            Symbol = SymbolText.Text.ToUpper().Trim(),
            TargetPrice = target,
            TriggerBelow = below,
            BasePrice = basePrice,
            IsTriggered = false
        };

        DialogResult = true;
        Close();
    }
}
