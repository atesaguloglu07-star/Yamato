using System;
using System.Windows;
using BorsaTakipUI.Models;

namespace BorsaTakipUI;

public partial class AddTransactionWindow : Window
{
    public PortfolioItem NewItem { get; private set; }

    public AddTransactionWindow()
    {
        InitializeComponent();
        PurchaseDatePicker.SelectedDate = DateTime.Now;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SymbolText.Text) ||
            string.IsNullOrWhiteSpace(CompanyNameText.Text) ||
            !int.TryParse(QuantityText.Text, out int quantity) || quantity <= 0 ||
            !decimal.TryParse(AveragePriceText.Text, out decimal price) || price < 0)
        {
            ErrorText.Text = "Lütfen tüm alanları geçerli değerlerle doldurun.";
            return;
        }

        NewItem = new PortfolioItem
        {
            Symbol = SymbolText.Text.ToUpper().Trim(),
            CompanyName = CompanyNameText.Text.Trim(),
            Quantity = quantity,
            AveragePrice = price,
            PurchaseDate = PurchaseDatePicker.SelectedDate ?? DateTime.Now
        };

        DialogResult = true;
        Close();
    }
}
