using System;
using System.Windows;
using NexusFolio.Models;

namespace NexusFolio;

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
        // NumberInput rather than decimal.TryParse: the target price must accept
        // both "1234.56" and "1234,56", exactly like the transaction dialog.
        if (string.IsNullOrWhiteSpace(SymbolText.Text) ||
            !NumberInput.TryParse(TargetPriceText.Text, out var target) || target <= 0)
        {
            ErrorText.Text = "Please fill in every field with a valid value.";
            return;
        }

        NewAlarm = new AlarmItem
        {
            Symbol = SymbolText.Text.ToUpper().Trim(),
            TargetPrice = target,
            TriggerBelow = DirectionBelow.IsChecked.GetValueOrDefault(),
            IsTriggered = false
        };

        DialogResult = true;
        Close();
    }
}
