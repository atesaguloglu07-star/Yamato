using System;
using System.Windows;
using BorsaTakipUI.Models;

namespace BorsaTakipUI;

public partial class AddAlarmWindow : Window
{
    public AlarmItem? NewAlarm { get; private set; }

    public AddAlarmWindow()
    {
        InitializeComponent();
    }

    public AddAlarmWindow(string defaultSymbol)
    {
        InitializeComponent();
        SymbolText.Text = defaultSymbol;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SymbolText.Text) ||
            !decimal.TryParse(TargetPriceText.Text, out decimal target) || target <= 0)
        {
            ErrorText.Text = "Lütfen tüm alanları geçerli değerlerle doldurun.";
            return;
        }

        NewAlarm = new AlarmItem
        {
            Symbol = SymbolText.Text.ToUpper().Trim(),
            TargetPrice = target,
            IsTriggered = false
        };

        DialogResult = true;
        Close();
    }
}
