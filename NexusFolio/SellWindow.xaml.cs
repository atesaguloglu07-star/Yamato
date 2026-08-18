using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexusFolio.Models;

namespace NexusFolio;

/// <summary>
/// Records selling all or part of a position.
///
/// The proceeds can be entered in lira as well as dollars: gold and silver are sold
/// at a jeweller for lira, and making the user convert by hand is both annoying and
/// a good way to book the wrong number. Everything is stored in USD, like the rest
/// of the portfolio.
/// </summary>
public partial class SellWindow : Window
{
    private readonly PortfolioItem _position;
    private readonly decimal _marketPrice;
    private readonly decimal _usdTryRate;

    /// <summary>Units sold, set only when the dialog is confirmed.</summary>
    public decimal SoldQuantity { get; private set; }

    /// <summary>Sale price per unit in USD.</summary>
    public decimal SellPrice { get; private set; }

    /// <summary>Commission paid to sell, in USD. Comes out of the proceeds.</summary>
    public decimal SellFee { get; private set; }

    public DateTime SaleDate { get; private set; }

    /// <param name="marketPrice">Current price per unit in USD, or 0 when unknown.</param>
    /// <param name="usdTryRate">Current USD/TRY rate, or 0 when unknown.</param>
    public SellWindow(PortfolioItem position, decimal marketPrice, decimal usdTryRate)
    {
        InitializeComponent();

        _position = position;
        _marketPrice = marketPrice;
        _usdTryRate = usdTryRate;

        HeadingText.Text = $"Sell {position.Symbol}";
        SubtitleText.Text = $"{position.CompanyName} · holding {PriceFormat.Quantity(position.Quantity)} " +
                            $"· bought at $ {PriceFormat.Money(position.AveragePrice)} per unit";

        QuantityText.Text = PriceFormat.Quantity(position.Quantity);
        SaleDatePicker.SelectedDate = DateTime.Now;

        // Lira is only offered when the rate is actually known; converting at a
        // guessed rate would book a wrong figure permanently.
        if (_usdTryRate > 0)
        {
            RateText.Text = $"1 USD = ₺ {_usdTryRate:N4} (live rate, used to convert)";
        }
        else
        {
            CurrencyTry.IsEnabled = false;
            RateText.Text = "Lira unavailable — the exchange rate could not be retrieved.";
        }

        UseMarketButton.Visibility = _marketPrice > 0 ? Visibility.Visible : Visibility.Collapsed;

        FillProceedsFromMarket();
        QuantityText.Focus();
        QuantityText.SelectAll();
    }

    private bool SellingInLira => CurrencyTry.IsChecked.GetValueOrDefault();

    /// <summary>True once the user types their own amount, so it is never overwritten.</summary>
    private bool _proceedsEdited;

    /// <summary>Set while the proceeds box is filled in code, so that does not count as editing.</summary>
    private bool _fillingProceeds;

    // Event handlers keep their exact WPF signatures and delegate to the real work.
    private void SaleDate_Changed(object sender, SelectionChangedEventArgs e) => Recalculate();
    private void UseMarket_Click(object sender, RoutedEventArgs e)
    {
        _proceedsEdited = false;
        FillProceedsFromMarket();
    }

    private void Field_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ReferenceEquals(sender, ProceedsText))
        {
            if (!_fillingProceeds) _proceedsEdited = true;
            Recalculate();
            return;
        }

        // Quantity changed. The amount received has to follow, otherwise the total
        // from a previous quantity is silently reused: selling 1 of 3.96 grams kept
        // the 3.96-gram total and booked a 281% gain that never happened.
        if (!_proceedsEdited) FillProceedsFromMarket();
        else Recalculate();
    }

    private void SellAll_Click(object sender, RoutedEventArgs e)
    {
        _proceedsEdited = false;
        QuantityText.Text = PriceFormat.Quantity(_position.Quantity);
        FillProceedsFromMarket();
    }

    /// <summary>Fills the proceeds with what the position is worth right now.</summary>
    private void FillProceedsFromMarket()
    {
        if (_marketPrice <= 0) return;
        if (!NumberInput.TryParse(QuantityText.Text, out var quantity) || quantity <= 0) return;

        var usd = _marketPrice * quantity;
        var amount = SellingInLira ? usd * _usdTryRate : usd;

        _fillingProceeds = true;
        ProceedsText.Text = amount.ToString("0.##");
        _fillingProceeds = false;

        Recalculate();
    }

    private void Currency_Changed(object sender, RoutedEventArgs e)
    {
        // Guard: the radio buttons fire during InitializeComponent, before the fields exist.
        if (ProceedsLabel == null) return;

        ProceedsLabel.Text = SellingInLira ? "Total received (₺)" : "Total received ($)";
        SellFeeLabel.Text = SellingInLira ? "Selling commission (₺)" : "Selling commission ($)";
        FillProceedsFromMarket();
    }

    private void Recalculate()
    {
        if (PreviewResultText == null) return;

        ErrorText.Text = string.Empty;

        if (!TryRead(out var quantity, out var sellPrice, out var sellFee, out var problem))
        {
            PreviewCostText.Text = string.Empty;
            PreviewProceedsText.Text = string.Empty;
            PreviewResultText.Text = "-";
            PreviewResultText.Foreground = Brush("#64748B");
            PreviewRemainingText.Text = problem ?? string.Empty;
            return;
        }

        // Both commissions belong in the preview. The purchase fee travels with the
        // units being sold — a third of the lot carries a third of what it cost to buy.
        var soldShare = _position.Quantity > 0 ? quantity / _position.Quantity : 1m;
        var buyFeeShare = _position.Fee * soldShare;

        var cost = (_position.AveragePrice * quantity) + buyFeeShare;
        var gross = sellPrice * quantity;
        var proceeds = gross - sellFee;
        var realized = proceeds - cost;
        var percentage = cost > 0 ? realized / cost * 100 : 0;

        PreviewCostText.Text = buyFeeShare > 0
            ? $"Cost of these units:  $ {cost:N2}   (including $ {buyFeeShare:N2} of the purchase commission)"
            : $"Cost of these units:  $ {cost:N2}";

        PreviewProceedsText.Text = sellFee > 0
            ? $"You receive:  $ {proceeds:N2}   ($ {gross:N2} less $ {sellFee:N2} commission)"
            : $"You receive:  $ {proceeds:N2}   (${PriceFormat.Money(sellPrice)} per unit)";

        PreviewResultText.Text = realized >= 0
            ? $"+$ {realized:N2}  ({percentage:+0.00;-0.00;0.00}%)"
            : $"-$ {Math.Abs(realized):N2}  ({percentage:+0.00;-0.00;0.00}%)";
        PreviewResultText.Foreground = Brush(realized >= 0 ? "#34D399" : "#F87171");

        var remaining = _position.Quantity - quantity;
        var note = remaining > 0
            ? $"{PriceFormat.Quantity(remaining)} left in the portfolio after this sale."
            : "This closes the position. It moves to your sales history.";

        // A unit price wildly away from the market is almost always a typo — an amount
        // meant as a total typed as a per-unit figure, or the wrong currency selected.
        // Better to question it now than to bank a 281% "gain" that never happened.
        if (_marketPrice > 0)
        {
            var ratio = sellPrice / _marketPrice;
            if (ratio > 1.5m || ratio < 0.5m)
            {
                note = $"⚠ That works out to $ {PriceFormat.Money(sellPrice)} per unit, " +
                       $"but the market is $ {PriceFormat.Money(_marketPrice)}. Check the amount.\n" + note;
            }
        }

        PreviewRemainingText.Text = note;
    }

    /// <summary>Reads the form, converting lira to USD when that is what was entered.</summary>
    private bool TryRead(out decimal quantity, out decimal sellPrice, out decimal sellFee, out string? problem)
    {
        quantity = 0m;
        sellPrice = 0m;
        sellFee = 0m;
        problem = null;

        if (!NumberInput.TryParse(QuantityText.Text, out quantity) || quantity <= 0)
        {
            problem = "Enter how many units you sold.";
            return false;
        }

        quantity = Math.Round(quantity, PriceFormat.QuantityDecimals, MidpointRounding.AwayFromZero);

        if (quantity > _position.Quantity)
        {
            problem = $"You only hold {PriceFormat.Quantity(_position.Quantity)}.";
            return false;
        }

        if (!NumberInput.TryParse(ProceedsText.Text, out var proceeds) || proceeds < 0)
        {
            problem = "Enter the total amount you received.";
            return false;
        }

        if (!NumberInput.TryParse(SellFeeText.Text, out var fee) || fee < 0)
        {
            problem = "Selling commission must be a number, or 0.";
            return false;
        }

        // The fee is entered alongside the proceeds, so it is in the same currency and
        // converts the same way. Reading it as dollars while the amount beside it was
        // lira would deduct roughly forty-eight times too much.
        var rate = SellingInLira ? _usdTryRate : 1m;

        var proceedsUsd = proceeds / rate;
        sellFee = fee / rate;

        // The per-unit price stays gross. It is a market price, and it is checked
        // against the live one to catch typos — netting a commission off it would make
        // every sale look like it happened slightly below the market.
        sellPrice = proceedsUsd / quantity;
        return true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryRead(out var quantity, out var sellPrice, out var sellFee, out var problem))
        {
            ErrorText.Text = problem ?? "Check the values above.";
            return;
        }

        SoldQuantity = quantity;
        SellPrice = sellPrice;
        SellFee = sellFee;
        SaleDate = SaleDatePicker.SelectedDate ?? DateTime.Now;

        DialogResult = true;
        Close();
    }

    private static SolidColorBrush Brush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));
}
