using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using NexusFolio.Models;

namespace NexusFolio.Services;

/// <summary>A single catalog entry from assets.json.</summary>
public class AssetDefinition
{
    [JsonPropertyName("symbol")] public string Symbol { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("category")] public string Category { get; set; } = string.Empty;

    /// <summary>"usd" = converted to USD, "native" = left in its own unit (index points, FX pairs).</summary>
    [JsonPropertyName("quote")] public string Quote { get; set; } = "usd";

    /// <summary>
    /// Symbol this asset is priced from, when it has no quote of its own.
    /// Used for unit conversions — gram gold is priced from the ounce contract.
    /// </summary>
    [JsonPropertyName("source")] public string? Source { get; set; }

    /// <summary>How many of this asset's units make up one unit of <see cref="Source"/>.</summary>
    [JsonPropertyName("divisor")] public decimal Divisor { get; set; }

    public bool IsNativeQuote => string.Equals(Quote, "native", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the price comes from another symbol in a different unit.</summary>
    public bool IsDerived => !string.IsNullOrWhiteSpace(Source) && Divisor > 0;
}

/// <summary>
/// Loads the catalog of trackable assets from Data/assets.json. The catalog is
/// not baked into the code: adding a new asset only means editing the JSON file,
/// no rebuild required.
/// </summary>
public class AssetCatalogService
{
    private const string CatalogFileName = "assets.json";

    /// <summary>Minimal list used so the app never opens empty when the catalog cannot be read.</summary>
    private static readonly AssetDefinition[] Fallback =
    {
        new() { Symbol = "BTC-USD", Name = "Bitcoin", Category = "Crypto" },
        new() { Symbol = "ETH-USD", Name = "Ethereum", Category = "Crypto" },
        new() { Symbol = "AAPL", Name = "Apple", Category = "US Stocks" },
        new() { Symbol = "MSFT", Name = "Microsoft", Category = "US Stocks" },
        new() { Symbol = "NVDA", Name = "NVIDIA", Category = "US Stocks" },
        new() { Symbol = "THYAO.IS", Name = "Türk Hava Yolları", Category = "Turkish Stocks" },
        new() { Symbol = "ASELS.IS", Name = "Aselsan", Category = "Turkish Stocks" },
        new() { Symbol = "GARAN.IS", Name = "Garanti BBVA", Category = "Turkish Stocks" },
        new() { Symbol = "GC=F", Name = "Gold", Category = "Commodities" },
        new() { Symbol = "TRY=X", Name = "USD/TRY", Category = "Forex", Quote = "native" }
    };

    /// <summary>Problem encountered while loading the catalog, if any — surfaced to the user.</summary>
    public string? LoadWarning { get; private set; }

    public IReadOnlyList<AssetDefinition> Definitions { get; private set; } = Array.Empty<AssetDefinition>();

    /// <summary>Constructor used by the app: looks for the catalog in the output folder.</summary>
    public AssetCatalogService() : this(ResolveCatalogPath())
    {
    }

    /// <summary>
    /// Constructor that takes the catalog path directly. Tests call this with a
    /// temporary file. A null path, or a file that cannot be read, falls back to
    /// the short list.
    /// </summary>
    public AssetCatalogService(string? catalogPath)
    {
        Definitions = Load(catalogPath);
    }

    /// <summary>Converts catalog entries into the model used on screen.</summary>
    public List<MarketItem> CreateMarketItems() => Definitions
        .Select(d => new MarketItem
        {
            Symbol = d.Symbol,
            Name = d.Name,
            Category = d.Category,
            Unit = d.IsNativeQuote ? string.Empty : "$"
        })
        .ToList();

    /// <summary>Assets priced from another symbol, with the unit divisor to apply.</summary>
    public IEnumerable<(string Symbol, string Source, decimal Divisor)> DerivedSymbols => Definitions
        .Where(d => d.IsDerived)
        .Select(d => (d.Symbol, d.Source!, d.Divisor));

    /// <summary>Symbols that must not be converted to USD (indices, currency pairs).</summary>
    public IEnumerable<string> NativeQuoteSymbols => Definitions.Where(d => d.IsNativeQuote).Select(d => d.Symbol);

    public IEnumerable<string> Categories => Definitions
        .Select(d => d.Category)
        .Where(c => !string.IsNullOrWhiteSpace(c))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(c => c, StringComparer.CurrentCulture);

    private List<AssetDefinition> Load(string? path)
    {
        if (path == null)
        {
            LoadWarning = $"{CatalogFileName} not found, using the short list.";
            return Fallback.ToList();
        }

        try
        {
            var json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<List<AssetDefinition>>(json);

            var valid = parsed?
                .Where(d => !string.IsNullOrWhiteSpace(d.Symbol))
                .GroupBy(d => d.Symbol.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var d = g.First();
                    d.Symbol = d.Symbol.Trim().ToUpperInvariant();
                    if (string.IsNullOrWhiteSpace(d.Name)) d.Name = d.Symbol;
                    if (string.IsNullOrWhiteSpace(d.Category)) d.Category = "Other";
                    return d;
                })
                .ToList();

            if (valid == null || valid.Count == 0)
            {
                LoadWarning = $"{CatalogFileName} is empty, using the short list.";
                return Fallback.ToList();
            }

            return valid;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            LoadWarning = $"{CatalogFileName} could not be read ({ex.GetType().Name}), using the short list.";
            return Fallback.ToList();
        }
    }

    /// <summary>
    /// Looks for the catalog in the output folder first (Data/assets.json), then in
    /// parent folders. That way it works both in a published build and during development.
    /// </summary>
    private static string? ResolveCatalogPath()
    {
        var directory = AppDomain.CurrentDomain.BaseDirectory;

        for (var i = 0; i < 6 && directory != null; i++)
        {
            var candidate = Path.Combine(directory, "Data", CatalogFileName);
            if (File.Exists(candidate)) return candidate;

            var flat = Path.Combine(directory, CatalogFileName);
            if (File.Exists(flat)) return flat;

            directory = Directory.GetParent(directory)?.FullName;
        }

        return null;
    }
}
