using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using NexusFolio.Models;
using NexusFolio.Services;

namespace NexusFolio;

/// <summary>
/// One asset's price history.
///
/// The Markets screen could say what something costs today and how it moved since
/// yesterday, and nothing else — which is enough to notice a price and not enough to
/// judge it. A 3% fall means one thing after a year of climbing and another after
/// six months of the same, and that is a question about the line, not the number.
///
/// Draws with the same chart code as the portfolio, so a price here and a portfolio
/// value there are read the same way.
/// </summary>
public partial class AssetChartWindow : Window
{
    private readonly PortfolioHistoryService _historyService;
    private readonly string _symbol;
    private readonly string _unit;

    private IReadOnlyList<PricePoint> _series = Array.Empty<PricePoint>();
    private HistoryRange _range = HistoryRange.OneYear;

    /// <summary>Guards against a slow response landing after the range changed again.</summary>
    private int _requestId;

    public AssetChartWindow(MarketItem asset, PortfolioHistoryService historyService)
    {
        InitializeComponent();

        _historyService = historyService;
        _symbol = asset.Symbol;
        _unit = string.IsNullOrEmpty(asset.Unit) ? string.Empty : asset.Unit + " ";

        Title = $"{asset.Symbol} — price history";
        SymbolText.Text = asset.Symbol;
        NameText.Text = asset.Name;

        PriceText.Text = asset.CurrentPriceFormatted;

        if (asset.PreviousClose > 0)
        {
            ChangeText.Text = $"{asset.DailyChangeArrow} {asset.DailyChangeFormatted} today";
            ChangeText.Foreground = Brush(asset.DailyChangeColor);
        }

        Loaded += async (_, _) => await LoadAsync();
    }

    private async void Range_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string tag } ||
            !Enum.TryParse<HistoryRange>(tag, out var range))
        {
            return;
        }

        _range = range;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var requestId = ++_requestId;

        foreach (var button in new[] { Range1M, Range3M, Range1Y })
        {
            button.Background = Brush(
                (string)button.Tag == _range.ToString() ? "#3B82F6" : "#1E293B");
        }

        ChartEmptyText.Visibility = Visibility.Visible;
        ChartEmptyText.Text = "Loading…";
        ChartCanvas.Children.Clear();
        RangeSummaryText.Text = string.Empty;

        // The same conversion the portfolio chart uses, so a lira-quoted stock is
        // shown in dollars here too rather than switching units between screens.
        var series = await _historyService.GetBenchmarkSeriesAsync(_symbol, _range);

        if (requestId != _requestId) return;

        _series = series;
        Redraw();
    }

    private void Redraw()
    {
        // The shared chart draws value against cost. There is no cost line for a bare
        // price, so both are set to the price: one line, drawn by the same code, and
        // the dashed series lands exactly underneath it rather than needing a second
        // rendering path to avoid.
        var points = _series.Select(p => new HistoryPoint(p.Date, p.Close, p.Close)).ToList();

        var drawn = PerformanceChart.Draw(
            ChartCanvas, points, ChartCanvas.ActualWidth, ChartCanvas.ActualHeight);

        ChartEmptyText.Visibility = drawn ? Visibility.Collapsed : Visibility.Visible;

        if (!drawn)
        {
            ChartEmptyText.Text = _series.Count == 0
                ? $"No price history could be retrieved for {_symbol}."
                : "Not enough history to draw a line over this range.";
            return;
        }

        var first = _series[0].Close;
        var last = _series[^1].Close;
        var change = first > 0 ? (last - first) / first * 100m : 0m;

        var direction = change >= 0 ? "up" : "down";

        RangeSummaryText.Text =
            $"{_range.Label()}: {_unit}{PriceFormat.Money(first)} on {_series[0].Date:MMM d, yyyy} → " +
            $"{_unit}{PriceFormat.Money(last)} — {direction} {Math.Abs(change):N2}%. " +
            $"High {_unit}{PriceFormat.Money(_series.Max(p => p.Close))}, " +
            $"low {_unit}{PriceFormat.Money(_series.Min(p => p.Close))}.";

        StatusText.Text = $"{_series.Count} daily closes.";
    }

    private void ChartHost_SizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private static SolidColorBrush Brush(string hex) =>
        new((Color)ColorConverter.ConvertFromString(hex));
}
