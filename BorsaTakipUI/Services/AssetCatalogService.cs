using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using BorsaTakipUI.Models;

namespace BorsaTakipUI.Services;

/// <summary>assets.json içindeki tek bir katalog kaydı.</summary>
public class AssetDefinition
{
    [JsonPropertyName("symbol")] public string Symbol { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("category")] public string Category { get; set; } = string.Empty;

    /// <summary>"usd" = USD'ye çevrilir, "native" = kendi biriminde bırakılır (endeks puanı, parite).</summary>
    [JsonPropertyName("quote")] public string Quote { get; set; } = "usd";

    public bool IsNativeQuote => string.Equals(Quote, "native", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// İzlenebilecek varlıkların kataloğunu Data/assets.json dosyasından yükler.
/// Katalog koda gömülü değildir: yeni varlık eklemek için yalnızca JSON dosyasını
/// düzenlemek yeterlidir, yeniden derleme gerekmez.
/// </summary>
public class AssetCatalogService
{
    private const string CatalogFileName = "assets.json";

    /// <summary>Katalog okunamazsa uygulamanın boş açılmaması için kullanılan asgari liste.</summary>
    private static readonly AssetDefinition[] Fallback =
    {
        new() { Symbol = "BTC-USD", Name = "Bitcoin", Category = "Kripto" },
        new() { Symbol = "ETH-USD", Name = "Ethereum", Category = "Kripto" },
        new() { Symbol = "AAPL", Name = "Apple", Category = "ABD Hisseleri" },
        new() { Symbol = "MSFT", Name = "Microsoft", Category = "ABD Hisseleri" },
        new() { Symbol = "NVDA", Name = "NVIDIA", Category = "ABD Hisseleri" },
        new() { Symbol = "THYAO.IS", Name = "Türk Hava Yolları", Category = "BİST" },
        new() { Symbol = "ASELS.IS", Name = "Aselsan", Category = "BİST" },
        new() { Symbol = "GARAN.IS", Name = "Garanti BBVA", Category = "BİST" },
        new() { Symbol = "GC=F", Name = "Altın (Gold)", Category = "Emtia" },
        new() { Symbol = "TRY=X", Name = "USD/TRY", Category = "Döviz", Quote = "native" }
    };

    /// <summary>Katalog yüklenirken oluşan sorun (varsa) — kullanıcıya bildirilir.</summary>
    public string? LoadWarning { get; private set; }

    public IReadOnlyList<AssetDefinition> Definitions { get; private set; } = Array.Empty<AssetDefinition>();

    /// <summary>Uygulamanın kullandığı kurucu: katalogu çıktı klasöründe arar.</summary>
    public AssetCatalogService() : this(ResolveCatalogPath())
    {
    }

    /// <summary>
    /// Katalog dosyasının yolunu doğrudan alan kurucu. Testler bunu geçici bir
    /// dosyayla çağırır. Yol null ise ya da dosya okunamazsa kısa listeye düşülür.
    /// </summary>
    public AssetCatalogService(string? catalogPath)
    {
        Definitions = Load(catalogPath);
    }

    /// <summary>Katalogdaki varlıkları ekranda kullanılan modele dönüştürür.</summary>
    public List<MarketItem> CreateMarketItems() => Definitions
        .Select(d => new MarketItem
        {
            Symbol = d.Symbol,
            Name = d.Name,
            Category = d.Category,
            Unit = d.IsNativeQuote ? string.Empty : "$"
        })
        .ToList();

    /// <summary>USD'ye çevrilmemesi gereken semboller (endeksler, pariteler).</summary>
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
            LoadWarning = $"{CatalogFileName} bulunamadı, kısa liste kullanılıyor.";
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
                    if (string.IsNullOrWhiteSpace(d.Category)) d.Category = "Diğer";
                    return d;
                })
                .ToList();

            if (valid == null || valid.Count == 0)
            {
                LoadWarning = $"{CatalogFileName} boş, kısa liste kullanılıyor.";
                return Fallback.ToList();
            }

            return valid;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            LoadWarning = $"{CatalogFileName} okunamadı ({ex.GetType().Name}), kısa liste kullanılıyor.";
            return Fallback.ToList();
        }
    }

    /// <summary>
    /// Katalogu önce çıktı klasöründe (Data/assets.json), bulunamazsa üst klasörlerde arar.
    /// Böylece hem yayınlanmış uygulamada hem de geliştirme sırasında çalışır.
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
