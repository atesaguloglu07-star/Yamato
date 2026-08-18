using System;
using System.Windows;
using NexusFolio.Models;

namespace NexusFolio;

/// <summary>
/// Corrects an already-recorded position.
///
/// Before this existed the only way to fix a mistyped quantity was to delete the row
/// and enter it again, which quietly lost the original purchase date — and with it
/// the history the performance chart is rebuilt from.
///
/// The hand-entered price lives here too, rather than behind its own button: one
/// place to change a position is easier to find than two.
/// </summary>
public partial class EditTransactionWindow : Window
{
    private readonly PortfolioItem _original;

    /// <summary>The edited position, set only when the dialog is confirmed.</summary>
    public PortfolioItem? UpdatedItem { get; private set; }

    public EditTransactionWindow(PortfolioItem item)
    {
        InitializeComponent();

        _original = item;

        HeadingText.Text = $"Edit {item.Symbol}";
        CompanyNameText.Text = item.CompanyName;
        AveragePriceText.Text = PriceFormat.Money(item.AveragePrice);
        QuantityText.Text = PriceFormat.Quantity(item.Quantity);
        PurchaseDatePicker.SelectedDate = item.PurchaseDate;
        DividendIncomeText.Text = item.DividendIncome.ToString("0.##");
        FeeText.Text = item.Fee.ToString("0.##");
        NoteText.Text = item.Note;

        if (item.IsManualPrice)
        {
            ManualPricePanel.Visibility = Visibility.Visible;
            ManualPriceText.Text = PriceFormat.Money(item.ManualPrice);
        }

        QuantityText.Focus();
        QuantityText.SelectAll();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(CompanyNameText.Text))
        {
            ErrorText.Text = "Asset name cannot be empty.";
            return;
        }

        if (!NumberInput.TryParse(QuantityText.Text, out var quantity) || quantity <= 0)
        {
            ErrorText.Text = "Quantity must be a number greater than 0 (fractions allowed, e.g. 0.0025).";
            return;
        }

        quantity = Math.Round(quantity, PriceFormat.QuantityDecimals, MidpointRounding.AwayFromZero);

        if (quantity <= 0)
        {
            ErrorText.Text = $"Quantity must be at least {PriceFormat.QuantityDecimals} decimal places in precision.";
            return;
        }

        if (!NumberInput.TryParse(AveragePriceText.Text, out var price) || price < 0)
        {
            ErrorText.Text = "Purchase price must be a valid number.";
            return;
        }

        if (!NumberInput.TryParse(DividendIncomeText.Text, out var dividend) || dividend < 0)
        {
            ErrorText.Text = "Dividend must be a valid number (enter 0 if there is none).";
            return;
        }

        if (!NumberInput.TryParse(FeeText.Text, out var fee) || fee < 0)
        {
            ErrorText.Text = "Commission must be a valid number (enter 0 if there was none).";
            return;
        }

        var manualPrice = _original.ManualPrice;

        if (_original.IsManualPrice)
        {
            if (!NumberInput.TryParse(ManualPriceText.Text, out manualPrice) || manualPrice <= 0)
            {
                ErrorText.Text = "Current price must be a number greater than 0.";
                return;
            }
        }

        UpdatedItem = new PortfolioItem
        {
            Id = _original.Id,
            Symbol = _original.Symbol,
            CompanyName = CompanyNameText.Text.Trim(),
            Quantity = quantity,
            AveragePrice = price,
            PurchaseDate = PurchaseDatePicker.SelectedDate ?? _original.PurchaseDate,
            DividendIncome = dividend,
            IsManualPrice = _original.IsManualPrice,
            ManualPrice = manualPrice,
            Fee = fee,
            Note = NoteText.Text.Trim()
        };

        DialogResult = true;
        Close();
    }
}
