using System.Windows;
using NexusFolio.Models;

namespace NexusFolio;

/// <summary>
/// Lets the user refresh the price of a hand-priced position (a TEFAS fund, say),
/// which no data source can quote for them.
/// </summary>
public partial class UpdatePriceWindow : Window
{
    /// <summary>The new price, set only when the dialog is confirmed.</summary>
    public decimal NewPrice { get; private set; }

    public UpdatePriceWindow(PortfolioItem item)
    {
        InitializeComponent();

        HeadingText.Text = item.Symbol;
        SubtitleText.Text = $"{item.CompanyName} · {PriceFormat.Quantity(item.Quantity)} units · " +
                            "you maintain this price yourself";

        // Pre-filled with the current value so a small correction is a small edit.
        PriceText.Text = PriceFormat.Money(item.ManualPrice);
        PriceText.SelectAll();
        PriceText.Focus();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        // NumberInput, not decimal.TryParse: "1234.56" and "1234,56" must both work.
        if (!NumberInput.TryParse(PriceText.Text, out var price) || price <= 0)
        {
            ErrorText.Text = "Price must be a number greater than 0.";
            return;
        }

        NewPrice = price;
        DialogResult = true;
        Close();
    }
}
