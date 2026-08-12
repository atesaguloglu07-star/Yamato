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
using BorsaTakipUI.Models;
using BorsaTakipUI.Services;

namespace BorsaTakipUI;

public partial class AddTransactionWindow : Window
{
    /// <summary>Arama yapılmadığında listede gösterilecek varlık sayısı.</summary>
    private const int BrowseLimit = 120;

    /// <summary>Arama sonuçlarında gösterilecek azami varlık sayısı.</summary>
    private const int SearchLimit = 60;

    private const string CustomCategory = "Katalogda Yok";

    private readonly AssetCatalogService _catalogService;
    private readonly MarketDataService _marketDataService;

    /// <summary>Seçilen varlık. Kullanıcı katalog dışı sembol yazdıysa "Katalogda Yok" kategorisinde olur.</summary>
    private AssetDefinition? _selected;

    /// <summary>Geç gelen fiyat yanıtı, sonradan seçilen başka bir varlığın üzerine yazmasın diye.</summary>
    private int _priceRequestId;

    public PortfolioItem? NewItem { get; private set; }

    public AddTransactionWindow(AssetCatalogService catalogService, MarketDataService marketDataService)
    {
        InitializeComponent();
        _catalogService = catalogService;
        _marketDataService = marketDataService;
        PurchaseDatePicker.SelectedDate = DateTime.Now;
    }

    // --- Varlık seçici ----------------------------------------------------

    private void SymbolField_Click(object sender, MouseButtonEventArgs e) => OpenPicker();

    private void OpenPicker()
    {
        PickerSearchBox.Text = string.Empty;
        RefreshPickerList();
        PickerPopup.IsOpen = true;
    }

    private void PickerPopup_Opened(object sender, EventArgs e)
    {
        // Popup yerleşimi bittikten sonra odağı arama kutusuna ver.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            PickerSearchBox.Focus();
            Keyboard.Focus(PickerSearchBox);
        }));
    }

    private void PickerSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshPickerList();

    /// <summary>Arama metnine göre listeyi kurar ve kategorilere göre gruplar.</summary>
    private void RefreshPickerList()
    {
        var raw = PickerSearchBox.Text?.Trim() ?? string.Empty;
        var matches = FindMatches(raw);

        // Katalogda olmayan bir sembol de eklenebilsin: en üste elle giriş seçeneği koy.
        var typedSymbol = raw.ToUpperInvariant();
        var isKnown = _catalogService.Definitions.Any(d => string.Equals(d.Symbol, typedSymbol, StringComparison.OrdinalIgnoreCase));

        var items = new List<AssetDefinition>();
        if (typedSymbol.Length > 0 && !isKnown)
        {
            items.Add(new AssetDefinition
            {
                Symbol = typedSymbol,
                Name = "Bu sembolü elle ekle (katalogda yok)",
                Category = CustomCategory
            });
        }

        items.AddRange(matches);

        var view = new CollectionViewSource { Source = items };
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AssetDefinition.Category)));
        PickerList.ItemsSource = view.View;

        PickerHintText.Text = raw.Length == 0
            ? $"{_catalogService.Definitions.Count} varlık · yazarak arayın (btc, aselsan, altın...)"
            : matches.Count == 0
                ? "Katalogda eşleşme yok — yukarıdaki seçenekle yine de ekleyebilirsiniz"
                : $"{matches.Count} sonuç";
    }

    private List<AssetDefinition> FindMatches(string query) =>
        AssetSearch.Find(_catalogService.Definitions, query,
            string.IsNullOrWhiteSpace(query) ? BrowseLimit : SearchLimit);

    private void PickerList_Click(object sender, MouseButtonEventArgs e)
    {
        // Tıklanan satırı doğrudan bul: grup başlığına ya da boşluğa tıklama seçim yapmasın.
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
                // Aramadan listeye geç
                if (PickerList.Items.Count > 0)
                {
                    PickerList.SelectedIndex = 0;
                    PickerList.UpdateLayout();
                    (PickerList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
                }
                e.Handled = true;
                break;

            case Key.Enter:
                // Enter doğrudan ilk sonucu seçer
                if (PickerList.Items.OfType<AssetDefinition>().FirstOrDefault() is { } first) Select(first);
                e.Handled = true;
                break;

            case Key.Escape:
                PickerPopup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    /// <summary>Seçimi uygular: alanları doldurur, güncel fiyatı getirir, listeyi kapatır.</summary>
    private void Select(AssetDefinition definition)
    {
        _selected = definition;

        var isCustom = string.Equals(definition.Category, CustomCategory, StringComparison.Ordinal);

        SelectedSymbolText.Text = definition.Symbol;
        SelectedSymbolText.Foreground = Brush("#FFFFFF");

        SelectedNameText.Text = isCustom
            ? "Katalogda yok — adı aşağıya kendiniz yazın"
            : $"{definition.Name}  ·  {definition.Category}";
        SelectedNameText.Foreground = Brush("#94A3B8");

        // İsim alanı: katalogdan seçildiyse otomatik dolar, elle girişte kullanıcıya bırakılır.
        if (!isCustom) CompanyNameText.Text = definition.Name;
        else if (IsAutoFilledName(CompanyNameText.Text)) CompanyNameText.Text = string.Empty;

        ErrorText.Text = string.Empty;
        PickerPopup.IsOpen = false;

        _ = ShowLivePriceAsync(definition.Symbol);
    }

    /// <summary>İsim alanındaki değer katalogdan otomatik gelmiş mi (yani üzerine yazılabilir mi)?</summary>
    private bool IsAutoFilledName(string name) =>
        !string.IsNullOrWhiteSpace(name) &&
        _catalogService.Definitions.Any(d => string.Equals(d.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Seçilen varlığın güncel fiyatını gösterir; alış fiyatını elle yazmayı gereksiz kılar.</summary>
    private async Task ShowLivePriceAsync(string symbol)
    {
        var requestId = ++_priceRequestId;

        LivePriceText.Text = "Güncel fiyat alınıyor...";
        LivePriceText.Foreground = Brush("#64748B");
        UseLivePriceButton.Visibility = Visibility.Collapsed;

        var price = await _marketDataService.GetCurrentPriceAsync(symbol);

        // Bu arada başka bir varlık seçildiyse geç gelen yanıtı yok say.
        if (requestId != _priceRequestId) return;

        if (price > 0)
        {
            LivePriceText.Text = $"Güncel: $ {PriceFormat.Money(price)}";
            LivePriceText.Foreground = Brush("#34D399");
            UseLivePriceButton.Tag = price;
            UseLivePriceButton.Visibility = Visibility.Visible;
        }
        else
        {
            LivePriceText.Text = "Güncel fiyat alınamadı — sembolü kontrol edin.";
            LivePriceText.Foreground = Brush("#FBBF24");
        }
    }

    private void UseLivePrice_Click(object sender, RoutedEventArgs e)
    {
        if (UseLivePriceButton.Tag is decimal price)
        {
            AveragePriceText.Text = PriceFormat.Money(price);
        }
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
            ErrorText.Text = "Lütfen yukarıdaki listeden bir varlık seçin.";
            return;
        }

        if (string.IsNullOrWhiteSpace(CompanyNameText.Text))
        {
            ErrorText.Text = "Varlık adı boş olamaz.";
            return;
        }

        if (!int.TryParse(QuantityText.Text, out var quantity) || quantity <= 0)
        {
            ErrorText.Text = "Miktar 0'dan büyük bir tam sayı olmalıdır.";
            return;
        }

        if (!decimal.TryParse(AveragePriceText.Text, out var price) || price < 0)
        {
            ErrorText.Text = "Alış fiyatı geçerli bir sayı olmalıdır.";
            return;
        }

        if (!decimal.TryParse(DividendIncomeText.Text, out var dividend) || dividend < 0)
        {
            ErrorText.Text = "Temettü geçerli bir sayı olmalıdır (yoksa 0 yazın).";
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
