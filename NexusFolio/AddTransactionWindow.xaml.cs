using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NexusFolio.Models;
using NexusFolio.Services;

namespace NexusFolio;

public partial class AddTransactionWindow : Window
{
    /// <summary>How many assets to list when no search term has been typed.</summary>
    private const int BrowseLimit = 120;

    /// <summary>Maximum number of assets shown in search results.</summary>
    private const int SearchLimit = 60;

    private const string CustomCategory = "Not In Catalog";

    private readonly AssetCatalogService _catalogService;
    private readonly MarketDataService _marketDataService;

    /// <summary>The selected asset. A symbol typed by hand lands in the "Not In Catalog" category.</summary>
    private AssetDefinition? _selected;

    /// <summary>Guards against a late price response overwriting a more recently selected asset.</summary>
    private int _priceRequestId;

    /// <summary>Flag that stops the quantity and amount fields from triggering each other.</summary>
    private bool _syncingFields;

    public PortfolioItem? NewItem { get; private set; }

    public AddTransactionWindow(AssetCatalogService catalogService, MarketDataService marketDataService)
    {
        InitializeComponent();
        _catalogService = catalogService;
        _marketDataService = marketDataService;
        PurchaseDatePicker.SelectedDate = DateTime.Now;
    }

    // --- Asset picker ------------------------------------------------------

    private void SymbolField_Click(object sender, MouseButtonEventArgs e) => OpenPicker();

    private void OpenPicker()
    {
        PickerSearchBox.Text = string.Empty;
        RefreshPickerList();
        PickerPopup.IsOpen = true;
    }

    private void PickerPopup_Opened(object sender, EventArgs e)
    {
        // Give focus to the search box once the popup has finished laying out.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            PickerSearchBox.Focus();
            Keyboard.Focus(PickerSearchBox);
        }));
    }

    private void PickerSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshPickerList();

    /// <summary>Builds the list from the search text and groups it by category.</summary>
    private void RefreshPickerList()
    {
        var raw = PickerSearchBox.Text?.Trim() ?? string.Empty;
        var matches = FindMatches(raw);

        // Allow adding a symbol that is not in the catalog: put a manual entry option on top.
        var typedSymbol = raw.ToUpperInvariant();
        var isKnown = _catalogService.Definitions.Any(d => string.Equals(d.Symbol, typedSymbol, StringComparison.OrdinalIgnoreCase));

        var items = new List<AssetDefinition>();
        if (typedSymbol.Length > 0 && !isKnown)
        {
            items.Add(new AssetDefinition
            {
                Symbol = typedSymbol,
                Name = "Add this symbol manually (not in catalog)",
                Category = CustomCategory
            });
        }

        items.AddRange(matches);

        var view = new CollectionViewSource { Source = items };
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AssetDefinition.Category)));
        PickerList.ItemsSource = view.View;

        PickerHintText.Text = raw.Length == 0
            ? $"{_catalogService.Definitions.Count} assets · type to search (btc, aselsan, gold...)"
            : matches.Count == 0
                ? "No match in the catalog — you can still add it with the option above"
                : $"{matches.Count} results";
    }

    private List<AssetDefinition> FindMatches(string query) =>
        AssetSearch.Find(_catalogService.Definitions, query,
            string.IsNullOrWhiteSpace(query) ? BrowseLimit : SearchLimit);

    private void PickerList_Click(object sender, MouseButtonEventArgs e)
    {
        // Resolve the clicked row directly: clicking a group header or empty space must not select.
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(PickerList, source) is ListBoxItem { DataContext: AssetDefinition definition })
        {
            Select(definition);
        }
    }

    private void PickerList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when PickerList.SelectedItem is AssetDefinition definition:
                Select(definition);
                e.Handled = true;
                break;

            case Key.Escape:
                PickerPopup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private void PickerSearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                // Move from the search box into the list
                if (PickerList.Items.Count > 0)
                {
                    PickerList.SelectedIndex = 0;
                    PickerList.UpdateLayout();
                    (PickerList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
                }
                e.Handled = true;
                break;

            case Key.Enter:
                // Enter picks the first result straight away
                if (PickerList.Items.OfType<AssetDefinition>().FirstOrDefault() is { } first) Select(first);
                e.Handled = true;
                break;

            case Key.Escape:
                PickerPopup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    /// <summary>Applies the selection: fills the fields, fetches the live price, closes the list.</summary>
    private void Select(AssetDefinition definition)
    {
        _selected = definition;

        var isCustom = string.Equals(definition.Category, CustomCategory, StringComparison.Ordinal);

        SelectedSymbolText.Text = definition.Symbol;
        SelectedSymbolText.Foreground = Brush("#FFFFFF");

        SelectedNameText.Text = isCustom
            ? "Not in the catalog — type its name below yourself"
            : $"{definition.Name}  ·  {definition.Category}";
        SelectedNameText.Foreground = Brush("#94A3B8");

        // Name field: auto-filled when picked from the catalog, left to the user on manual entry.
        if (!isCustom) CompanyNameText.Text = definition.Name;
        else if (IsAutoFilledName(CompanyNameText.Text)) CompanyNameText.Text = string.Empty;

        ErrorText.Text = string.Empty;
        PickerPopup.IsOpen = false;

        _ = ShowLivePriceAsync(definition.Symbol);
    }

    /// <summary>Did the name come from the catalog automatically (i.e. is it safe to overwrite)?</summary>
    private bool IsAutoFilledName(string name) =>
        !string.IsNullOrWhiteSpace(name) &&
        _catalogService.Definitions.Any(d => string.Equals(d.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Shows the selected asset's live price, so the purchase price need not be typed.</summary>
    private async Task ShowLivePriceAsync(string symbol)
    {
        var requestId = ++_priceRequestId;

        LivePriceText.Text = "Fetching live price...";
        LivePriceText.Foreground = Brush("#64748B");
        UseLivePriceButton.Visibility = Visibility.Collapsed;

        var price = await _marketDataService.GetCurrentPriceAsync(symbol);

        // If another asset was selected meanwhile, ignore this late response.
        if (requestId != _priceRequestId) return;

        if (price > 0)
        {
            LivePriceText.Text = $"Live: $ {PriceFormat.Money(price)}";
            LivePriceText.Foreground = Brush("#34D399");
            UseLivePriceButton.Tag = price;
            UseLivePriceButton.Visibility = Visibility.Visible;
        }
        else
        {
            LivePriceText.Text = "Could not fetch the live price — check the symbol.";
            LivePriceText.Foreground = Brush("#FBBF24");
        }
    }

    private void UseLivePrice_Click(object sender, RoutedEventArgs e)
    {
        if (UseLivePriceButton.Tag is decimal price)
        {
            AveragePriceText.Text = PriceFormat.Money(price);

            // If the amount was typed first, computing the quantity once the price arrives.
            if (!string.IsNullOrWhiteSpace(TotalCostText.Text)) RecalculateQuantityFromTotal();
        }
    }

    // --- Miktar / tutar ---------------------------------------------------

    /// <summary>
    /// Echoes back the value that was understood when the quantity is typed by hand,
    /// so there is never any doubt about whether "0.0025" or "0,0025" was read.
    /// </summary>
    private void QuantityText_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingFields) return;

        // Once the quantity is edited by hand, the amount field no longer describes it.
        _syncingFields = true;
        TotalCostText.Text = string.Empty;
        _syncingFields = false;

        var raw = QuantityText.Text?.Trim() ?? string.Empty;

        if (raw.Length == 0)
        {
            QuantityHintText.Text = string.Empty;
            return;
        }

        if (!NumberInput.TryParse(raw, out var quantity) || quantity <= 0)
        {
            QuantityHintText.Text = "Quantity must be a number greater than 0.";
            return;
        }

        var price = ResolveUnitPrice();

        QuantityHintText.Text = price > 0
            ? $"{PriceFormat.Quantity(quantity)} units · about $ {PriceFormat.Money(quantity * price)}"
            : $"Okunan miktar: {PriceFormat.Quantity(quantity)}";
    }

    /// <summary>Computes the quantity by dividing the amount by the price.</summary>
    private void TotalCostText_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingFields) return;
        RecalculateQuantityFromTotal();
    }

    private void RecalculateQuantityFromTotal()
    {
        var raw = TotalCostText.Text?.Trim() ?? string.Empty;

        if (raw.Length == 0)
        {
            QuantityHintText.Text = string.Empty;
            return;
        }

        if (!NumberInput.TryParse(raw, out var total) || total <= 0)
        {
            QuantityHintText.Text = "Amount must be a number greater than 0.";
            return;
        }

        var price = ResolveUnitPrice();

        if (price <= 0)
        {
            QuantityHintText.Text = "To compute the quantity, enter the purchase price first " +
                                    "or select the asset and click \"use this price\".";
            return;
        }

        var quantity = total / price;

        _syncingFields = true;
        QuantityText.Text = PriceFormat.Quantity(quantity);
        _syncingFields = false;

        QuantityHintText.Text =
            $"$ {PriceFormat.Money(total)} ÷ $ {PriceFormat.Money(price)} = {PriceFormat.Quantity(quantity)} adet";
    }

    /// <summary>Unit price used for the calculation: the typed one first, otherwise the live price.</summary>
    private decimal ResolveUnitPrice()
    {
        if (NumberInput.TryParse(AveragePriceText.Text, out var typed) && typed > 0) return typed;

        return UseLivePriceButton.Tag is decimal live && live > 0 ? live : 0m;
    }

    // --- Kaydetme ---------------------------------------------------------

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null || string.IsNullOrWhiteSpace(_selected.Symbol))
        {
            ErrorText.Text = "Please select an asset from the list above.";
            return;
        }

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

        // Reduce the input to the precision actually stored, so what is shown is what is saved.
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

        NewItem = new PortfolioItem
        {
            Symbol = _selected.Symbol.ToUpperInvariant().Trim(),
            CompanyName = CompanyNameText.Text.Trim(),
            Quantity = quantity,
            AveragePrice = price,
            PurchaseDate = PurchaseDatePicker.SelectedDate ?? DateTime.Now,
            DividendIncome = dividend
        };

        DialogResult = true;
        Close();
    }

    private static SolidColorBrush Brush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));
}
