using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using NexusFolio.Models;

namespace NexusFolio.Services;

/// <summary>The rebuilt history, plus anything the user should know about its accuracy.</summary>
public class PortfolioHistory
{
    public IReadOnlyList<HistoryPoint> Points { get; init; } = Array.Empty<HistoryPoint>();

    /// <summary>Caveat about the data, or null when the series is complete.</summary>
    public string? Warning { get; init; }

    public bool HasData => Points.Count > 0;
}

/// <summary>
/// Fetches daily closing prices and turns them into a portfolio value history.
///
/// The app stores no historical snapshots, so the chart is reconstructed instead:
/// each position's purchase date and quantity are already recorded, and the closing
/// prices come from the same service that quotes live prices. That means the chart
/// is useful immediately rather than only from the day this feature was added.
///
/// Responses are cached per symbol and range because switching between 1M/3M/1Y
/// otherwise refetches everything and trips the rate limit.
/// </summary>
public class PortfolioHistoryService
{
    private readonly HttpClient _httpClient;
    private readonly ConcurrentDictionary<string, SymbolSeries> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _cachedAt = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Symbol → the symbol it is priced from, and the unit divisor.</summary>
    private readonly ConcurrentDictionary<string, (string Source, decimal Divisor)> _derived =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Mirrors the live service: assets priced from another symbol in a different
    /// unit (gram gold from the ounce contract) need the same treatment here, or
    /// the chart would report no history for them.
    /// </summary>
    public void RegisterDerivedSymbols(IEnumerable<(string Symbol, string Source, decimal Divisor)> derived)
    {
        foreach (var (symbol, source, divisor) in derived)
        {
            if (string.IsNullOrWhiteSpace(symbol) || string.IsNullOrWhiteSpace(source) || divisor <= 0) continue;
            _derived[symbol.Trim().ToUpperInvariant()] = (source.Trim().ToUpperInvariant(), divisor);
        }
    }

    public PortfolioHistoryService()
    {
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _httpClient.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0 Safari/537.36");
        _httpClient.DefaultRequestHeaders.Add("Accept", "application/json");
    }

    /// <summary>Rebuilds the value and cost history from open positions and closed trades.</summary>
    public async Task<PortfolioHistory> BuildAsync(
        IReadOnlyList<PortfolioItem> positions,
        IReadOnlyList<SaleItem> sales,
        HistoryRange range)
    {
        if (positions.Count == 0 && sales.Count == 0)
            return new PortfolioHistory { Warning = "Add a transaction to see how your portfolio moves." };

        // Hand-priced rows have no history to fetch; they are held flat by the builder.
        // Sold symbols are fetched too: they still have to be priced for the days they
        // were held, or the chart would pretend they were never owned.
        var symbols = positions.Where(p => !p.IsManualPrice).Select(p => p.Symbol)
            .Concat(sales.Select(s => s.Symbol))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var fetched = new Dictionary<string, SymbolSeries>(StringComparer.OrdinalIgnoreCase);
        var failed = new List<string>();

        foreach (var symbol in symbols)
        {
            // A derived asset is fetched through its source, then scaled to its own unit.
            var hasRule = _derived.TryGetValue(symbol, out var rule);
            var series = await GetSeriesAsync(hasRule ? rule.Source : symbol, range);

            if (series == null || series.Points.Count == 0)
            {
                failed.Add(symbol);
                continue;
            }

            fetched[symbol] = hasRule ? Scale(series, symbol, rule.Divisor) : series;
        }

        // Rates for every non-USD currency held, so past prices convert at the rate
        // that applied on the day rather than today's.
        var usdSeries = new Dictionary<string, SymbolSeries>(StringComparer.OrdinalIgnoreCase);

        foreach (var (symbol, series) in fetched)
        {
            if (string.Equals(series.Currency, "USD", StringComparison.OrdinalIgnoreCase))
            {
                usdSeries[symbol] = series;
                continue;
            }

            var rates = await GetSeriesAsync($"{series.Currency.ToUpperInvariant()}=X", range);
            if (rates == null || rates.Points.Count == 0)
            {
                failed.Add(symbol);
                continue;
            }

            usdSeries[symbol] = PortfolioSeriesBuilder.ToUsd(series, rates.Points);
        }

        var to = DateOnly.FromDateTime(DateTime.Now);
        var from = to.AddDays(-range.Days());

        var timeline = PortfolioSeriesBuilder.TimelineOf(usdSeries.Values, from, to);
        var points = PortfolioSeriesBuilder.Build(positions, sales, usdSeries, timeline);

        return new PortfolioHistory { Points = points, Warning = DescribeGaps(positions, failed) };
    }

    /// <summary>Restates a series in a smaller unit, keeping its currency and dates.</summary>
    private static SymbolSeries Scale(SymbolSeries series, string symbol, decimal divisor) => new()
    {
        Symbol = symbol,
        Currency = series.Currency,
        Points = series.Points.Select(p => new PricePoint(p.Date, p.Close / divisor)).ToList()
    };

    /// <summary>
    /// Tells the user where the line is an approximation. A chart that quietly mixes
    /// estimated and real values is worse than one that says which is which.
    /// </summary>
    private static string? DescribeGaps(IReadOnlyList<PortfolioItem> positions, IReadOnlyList<string> failed)
    {
        var notes = new List<string>();

        var manual = positions.Count(p => p.IsManualPrice);
        if (manual > 0)
            notes.Add($"{manual} hand-priced {(manual == 1 ? "asset is" : "assets are")} held flat — no history exists for them.");

        var distinctFailed = failed.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinctFailed.Count > 0)
            notes.Add($"No history for {string.Join(", ", distinctFailed)}.");

        return notes.Count == 0 ? null : string.Join("  ", notes);
    }

    private async Task<SymbolSeries?> GetSeriesAsync(string symbol, HistoryRange range)
    {
        var key = $"{symbol}|{range}";

        if (_cache.TryGetValue(key, out var cached) &&
            _cachedAt.TryGetValue(key, out var at) &&
            DateTime.Now - at < CacheLifetime)
        {
            return cached;
        }

        var series = await FetchSeriesAsync(symbol, range);
        if (series == null) return null;

        _cache[key] = series;
        _cachedAt[key] = DateTime.Now;
        return series;
    }

    private async Task<SymbolSeries?> FetchSeriesAsync(string symbol, HistoryRange range)
    {
        var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(symbol)}" +
                  $"?range={range.YahooRange()}&interval=1d";

        try
        {
            using var response = await _httpClient.GetAsync(url);
            if (!response.IsSuccessStatusCode) return null;

            var json = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(json);

            var result = document.RootElement.GetProperty("chart").GetProperty("result");
            if (result.GetArrayLength() == 0) return null;

            var node = result[0];
            var meta = node.GetProperty("meta");
            var currency = meta.TryGetProperty("currency", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString() ?? "USD"
                : "USD";

            var timestamps = node.GetProperty("timestamp");
            var closes = node.GetProperty("indicators").GetProperty("quote")[0].GetProperty("close");

            var points = new List<PricePoint>(timestamps.GetArrayLength());

            for (var i = 0; i < timestamps.GetArrayLength(); i++)
            {
                var close = closes[i];
                if (close.ValueKind != JsonValueKind.Number) continue; // holidays come back as null

                var date = DateOnly.FromDateTime(
                    DateTimeOffset.FromUnixTimeSeconds(timestamps[i].GetInt64()).LocalDateTime);

                points.Add(new PricePoint(date, close.GetDecimal()));
            }

            // Index points and currency pairs are not monetary amounts, so they are
            // never converted — the same rule the live quotes follow.
            if (symbol.StartsWith('^') || symbol.EndsWith("=X", StringComparison.OrdinalIgnoreCase))
                currency = "USD";

            return new SymbolSeries { Symbol = symbol, Currency = currency, Points = points };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }
}
