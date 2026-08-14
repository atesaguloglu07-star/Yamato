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

    // Event handlers keep their exact WPF signatures and delegate to the real work.
    private void Field_TextChanged(object sender, TextChangedEventArgs e) => Recalculate();
    private void SaleDate_Changed(object sender, SelectionChangedEventArgs e) => Recalculate();
    private void UseMarket_Click(object sender, RoutedEventArgs e) => FillProceedsFromMarket();

    private void SellAll_Click(object sender, RoutedEventArgs e)
    {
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

        ProceedsText.Text = amount.ToString("0.##");
        Recalculate();
    }

    private void Currency_Changed(object sender, RoutedEventArgs e)
    {
        // Guard: the radio buttons fire during InitializeComponent, before the fields exist.
        if (ProceedsLabel == null) return;

        ProceedsLabel.Text = SellingInLira ? "Total received (₺)" : "Total received ($)";
        FillProceedsFromMarket();
    }

    private void Recalculate()
    {
        if (PreviewResultText == null) return;

        ErrorText.Text = string.Empty;

        if (!TryRead(out var quantity, out var sellPrice, out var problem))
        {
            PreviewCostText.Text = string.Empty;
            PreviewProceedsText.Text = string.Empty;
            PreviewResultText.Text = "-";
            PreviewResultText.Foreground = Brush("#64748B");
            PreviewRemainingText.Text = problem ?? string.Empty;
            return;
        }

        var cost = _position.AveragePrice * quantity;
        var proceeds = sellPrice * quantity;
        var realized = proceeds - cost;
        var percentage = cost > 0 ? realized / cost * 100 : 0;

        PreviewCostText.Text = $"Cost of these units:  $ {cost:N2}";
        PreviewProceedsText.Text = $"You receive:  $ {proceeds:N2}   (${PriceFormat.Money(sellPrice)} per unit)";

        PreviewResultText.Text = realized >= 0
            ? $"+$ {realized:N2}  ({percentage:+0.00;-0.00;0.00}%)"
            : $"-$ {Math.Abs(realized):N2}  ({percentage:+0.00;-0.00;0.00}%)";
        PreviewResultText.Foreground = Brush(realized >= 0 ? "#34D399" : "#F87171");

        var remaining = _position.Quantity - quantity;
        PreviewRemainingText.Text = remaining > 0
            ? $"{PriceFormat.Quantity(remaining)} left in the portfolio after this sale."
            : "This closes the position. It moves to your sales history.";
    }

    /// <summary>Reads the form, converting lira to USD when that is what was entered.</summary>
    private bool TryRead(out decimal quantity, out decimal sellPrice, out string? problem)
    {
        quantity = 0m;
        sellPrice = 0m;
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

        var proceedsUsd = SellingInLira ? proceeds / _usdTryRate : proceeds;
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
        if (!TryRead(out var quantity, out var sellPrice, out var problem))
        {
            ErrorText.Text = problem ?? "Check the values above.";
            return;
        }

        SoldQuantity = quantity;
        SellPrice = sellPrice;
        SaleDate = SaleDatePicker.SelectedDate ?? DateTime.Now;

        DialogResult = true;
        Close();
    }

    private static SolidColorBrush Brush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));
}
