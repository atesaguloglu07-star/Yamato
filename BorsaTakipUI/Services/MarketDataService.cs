using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BorsaTakipUI.Services;

/// <summary>
/// Önbellekte tutulan tek bir sembolün güncel fiyat bilgisi. Fiyatlar daima USD bazındadır.
/// </summary>
public class Quote
{
    public string Symbol { get; init; } = string.Empty;
    public decimal Price { get; set; }
    public decimal PreviousClose { get; set; }
    public string Currency { get; set; } = "USD";
    public DateTime UpdatedAt { get; set; }

    public decimal DailyChange => PreviousClose > 0 ? Price - PreviousClose : 0;
    public decimal DailyChangePercentage => PreviousClose > 0 ? (Price - PreviousClose) / PreviousClose * 100 : 0;
}

/// <summary>
/// Tüm piyasa verisini tek bir toplu istekle çeken, USD'ye çeviren ve önbellekleyen servis.
///
/// Önemli: Sembol başına ayrı istek atmak Yahoo tarafından hızla rate-limit'lenir (HTTP 429) ve
/// veriler sessizce eskir. Bu yüzden bütün semboller (piyasa listesi + portföy + alarmlar)
/// tek seferde toplanıp 40'lık gruplar hâlinde tek uçtan çekilir.
/// </summary>
public class MarketDataService
{
    // Yahoo spark uç noktası tek istekte en fazla 20 sembol kabul eder; aşılırsa HTTP 400 döner.
    private const int BatchSize = 20;
    private const int MaxFallbackPerRefresh = 6;
    private static readonly TimeSpan FallbackCooldown = TimeSpan.FromMinutes(10);

    private readonly HttpClient _httpClient;
    private readonly ConcurrentDictionary<string, Quote> _quotes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _currencies = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, decimal> _fxRates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _fallbackCooldown = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _nativeQuoteSymbols = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private int _consecutiveFailures;
    private DateTime _nextAttemptAt = DateTime.MinValue;

    /// <summary>Fiyatların en son başarıyla güncellendiği an. DateTime.MinValue = hiç veri alınamadı.</summary>
    public DateTime LastSuccessfulUpdate { get; private set; } = DateTime.MinValue;

    /// <summary>Son denemede oluşan hata (kullanıcıya gösterilir). Başarılıysa null.</summary>
    public string? LastError { get; private set; }

    /// <summary>Güncel USD/TRY kuru. Bilinmiyorsa 0.</summary>
    public decimal UsdTryRate => _fxRates.TryGetValue("TRY", out var r) ? r : 0m;

    public MarketDataService()
    {
        _httpClient = new HttpClient
        {
            // Toplu istek tek sembolden yavaştır; 15 sn makul bir üst sınır.
            Timeout = TimeSpan.FromSeconds(15)
        };
        _httpClient.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0 Safari/537.36");
        _httpClient.DefaultRequestHeaders.Add("Accept", "application/json");
    }

    /// <summary>
    /// USD'ye çevrilmeden, kendi biriminde saklanacak sembolleri bildirir.
    /// Endeks puanları (XU100.IS, ^GSPC) ve döviz pariteleri para tutarı değildir;
    /// bunları kura bölmek anlamsız bir sayı üretir.
    /// </summary>
    public void RegisterNativeQuoteSymbols(IEnumerable<string> symbols)
    {
        foreach (var symbol in symbols.Where(s => !string.IsNullOrWhiteSpace(s)))
            _nativeQuoteSymbols.Add(symbol.Trim().ToUpperInvariant());
    }

    /// <summary>Önbellekteki fiyatı (USD) döndürür; sembol hiç çözülemediyse false.</summary>
    public bool TryGetPrice(string symbol, out decimal price)
    {
        if (!string.IsNullOrWhiteSpace(symbol) && _quotes.TryGetValue(symbol.Trim(), out var quote) && quote.Price > 0)
        {
            price = quote.Price;
            return true;
        }

        price = 0m;
        return false;
    }

    public Quote? GetQuote(string symbol)
        => string.IsNullOrWhiteSpace(symbol) ? null : _quotes.TryGetValue(symbol.Trim(), out var q) ? q : null;

    /// <summary>
    /// Verilen tüm sembolleri tek turda günceller. Aynı anda ikinci bir tur başlatılmaz,
    /// arka arkaya hatalarda artan bekleme (backoff) uygulanır.
    /// </summary>
    /// <param name="force">true ise hata sonrası bekleme süresi yok sayılır (manuel yenileme için).</param>
    /// <returns>En az bir sembol güncellenebildiyse true.</returns>
    public async Task<bool> RefreshAsync(IEnumerable<string> symbols, bool force = false)
    {
        var wanted = symbols
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (wanted.Count == 0) return true;

        // Önceki tur hâlâ sürüyorsa bu turu atla (istek yığılmasını engeller).
        if (!await _refreshLock.WaitAsync(0)) return false;

        try
        {
            if (!force && DateTime.Now < _nextAttemptAt) return false;

            // Manuel yenilemede geçici olarak engellenen sembollere de yeniden şans verilir.
            if (force) _fallbackCooldown.Clear();

            // 1) İstenen sembollerin yanına gereken döviz paritelerini ekle (ör. BIST için TRY=X).
            var request = new List<string>(wanted);
            foreach (var currency in wanted.Select(CurrencyOf).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (IsUsd(currency)) continue;
                var pair = FxSymbolFor(currency);
                if (!request.Contains(pair, StringComparer.OrdinalIgnoreCase)) request.Add(pair);
            }

            // 2) 40'lık gruplar hâlinde topluca çek.
            var raw = new Dictionary<string, (decimal Price, decimal PreviousClose)>(StringComparer.OrdinalIgnoreCase);
            var failedBatches = 0;
            var totalBatches = 0;

            foreach (var batch in request.Chunk(BatchSize))
            {
                totalBatches++;
                var batchResult = await FetchSparkBatchAsync(batch);
                if (batchResult == null)
                {
                    failedBatches++;
                    continue;
                }

                foreach (var kv in batchResult) raw[kv.Key] = kv.Value;
            }

            // 3) Önce kurları güncelle; hisse fiyatlarının çevrimi bunlara bağlı.
            foreach (var kv in raw.Where(kv => kv.Key.EndsWith("=X", StringComparison.OrdinalIgnoreCase)))
            {
                if (kv.Value.Price > 0) _fxRates[kv.Key[..^2]] = kv.Value.Price;
            }

            // 4) Fiyatları USD'ye çevirip önbelleğe yaz.
            var resolved = 0;
            foreach (var symbol in wanted)
            {
                if (raw.TryGetValue(symbol, out var v) && v.Price > 0 && StoreQuote(symbol, v.Price, v.PreviousClose))
                    resolved++;
            }

            // 5) Toplu uçtan dönmeyen semboller için sınırlı sayıda tekil yedek istek.
            //    (Yeni eklenen ya da yazımı farklı semboller burada çözülür ve para birimi öğrenilir.)
            var missing = wanted
                .Where(s => !_quotes.ContainsKey(s) || _quotes[s].Price <= 0)
                .Where(s => !_fallbackCooldown.TryGetValue(s, out var until) || DateTime.Now >= until)
                .Take(MaxFallbackPerRefresh)
                .ToList();

            foreach (var symbol in missing)
            {
                if (await FetchSingleAsync(symbol)) resolved++;
                else _fallbackCooldown[symbol] = DateTime.Now + FallbackCooldown;
            }

            if (resolved > 0)
            {
                LastSuccessfulUpdate = DateTime.Now;
                _consecutiveFailures = 0;
                _nextAttemptAt = DateTime.MinValue;
                LastError = failedBatches > 0 && failedBatches < totalBatches
                    ? "Bazı semboller güncellenemedi."
                    : null;
                return true;
            }

            RegisterFailure(LastError ?? "Fiyat verisi alınamadı.");
            return false;
        }
        catch (Exception ex)
        {
            RegisterFailure(Describe(ex));
            return false;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>
    /// Tek sembol için fiyat. Önce önbelleğe bakar, yoksa tekil istek atar.
    /// Toplu güncelleme akışının dışında (ör. dialog doğrulaması) kullanılmalıdır.
    /// </summary>
    public async Task<decimal> GetCurrentPriceAsync(string symbol)
    {
        if (TryGetPrice(symbol, out var cached)) return cached;
        await FetchSingleAsync(symbol.Trim().ToUpperInvariant());
        return TryGetPrice(symbol, out var fetched) ? fetched : 0m;
    }

    // --- Ağ katmanı -------------------------------------------------------

    private async Task<Dictionary<string, (decimal Price, decimal PreviousClose)>?> FetchSparkBatchAsync(IEnumerable<string> batch)
    {
        var query = string.Join(",", batch.Select(Uri.EscapeDataString));
        var url = $"https://query1.finance.yahoo.com/v8/finance/spark?symbols={query}";

        try
        {
            using var response = await _httpClient.GetAsync(url);
            var json = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                LastError = DescribeHttpError(response.StatusCode, json);
                return null;
            }

            using var document = JsonDocument.Parse(json);

            var result = new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                var price = LastCloseOf(property.Value);
                var previousClose = property.Value.TryGetProperty("previousClose", out var prev) && prev.ValueKind == JsonValueKind.Number
                    ? prev.GetDecimal()
                    : 0m;

                if (price <= 0) price = previousClose;
                if (price > 0) result[property.Name] = (price, previousClose);
            }

            return result;
        }
        catch (Exception ex)
        {
            LastError = Describe(ex);
            return null;
        }
    }

    /// <summary>close dizisindeki son geçerli (null olmayan) değeri döndürür.</summary>
    private static decimal LastCloseOf(JsonElement data)
    {
        if (!data.TryGetProperty("close", out var closes) || closes.ValueKind != JsonValueKind.Array) return 0m;

        for (var i = closes.GetArrayLength() - 1; i >= 0; i--)
        {
            if (closes[i].ValueKind == JsonValueKind.Number) return closes[i].GetDecimal();
        }

        return 0m;
    }

    /// <summary>
    /// Tekil chart uç noktası. Toplu uçtan farkı: para birimini de bildirir, böylece
    /// bilinmeyen bir sembolün kuru bir daha tahmin edilmek zorunda kalmaz.
    /// </summary>
    private async Task<bool> FetchSingleAsync(string symbol)
    {
        var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(symbol)}?interval=1d";

        try
        {
            using var response = await _httpClient.GetAsync(url);
            var json = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                // Geçersiz sembol 404 döner; bu bir bağlantı hatası değildir, sessizce geçilir.
                if (response.StatusCode != HttpStatusCode.NotFound)
                    LastError = DescribeHttpError(response.StatusCode, json);
                return false;
            }

            using var document = JsonDocument.Parse(json);

            var meta = document.RootElement.GetProperty("chart").GetProperty("result")[0].GetProperty("meta");

            if (meta.TryGetProperty("currency", out var currencyElement) && currencyElement.ValueKind == JsonValueKind.String)
            {
                var currency = currencyElement.GetString();
                if (!string.IsNullOrWhiteSpace(currency)) _currencies[symbol] = currency;
            }

            var price = meta.TryGetProperty("regularMarketPrice", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDecimal() : 0m;
            var previousClose = meta.TryGetProperty("chartPreviousClose", out var pc) && pc.ValueKind == JsonValueKind.Number ? pc.GetDecimal() : 0m;

            return price > 0 && StoreQuote(symbol, price, previousClose);
        }
        catch (Exception ex)
        {
            LastError = Describe(ex);
            return false;
        }
    }

    // --- Çevrim ve önbellek ----------------------------------------------

    /// <summary>Ham (yerel para birimli) fiyatı USD'ye çevirip önbelleğe yazar.</summary>
    private bool StoreQuote(string symbol, decimal rawPrice, decimal rawPreviousClose)
    {
        var currency = CurrencyOf(symbol);
        var factor = 1m;

        // Kurun kendisi (TRY=X) ve endeks puanları çevrilmez; para tutarı değillerdir.
        if (!IsNativeQuote(symbol) && !IsUsd(currency))
        {
            // GBp/ZAc gibi alt birimler ana birimin yüzde biridir.
            var isMinorUnit = currency is "GBp" or "ZAc" or "ILA";
            var majorCurrency = currency.ToUpperInvariant();

            if (!_fxRates.TryGetValue(majorCurrency, out var rate) || rate <= 0)
            {
                // Kur henüz bilinmiyor: eski değeri bozmaktansa bu turu atla.
                return false;
            }

            factor = (isMinorUnit ? 0.01m : 1m) / rate;
        }

        var quote = _quotes.GetOrAdd(symbol, s => new Quote { Symbol = s });
        quote.Price = rawPrice * factor;
        quote.PreviousClose = rawPreviousClose * factor;
        quote.Currency = currency;
        quote.UpdatedAt = DateTime.Now;
        _fallbackCooldown.TryRemove(symbol, out _);
        return true;
    }

    /// <summary>
    /// Sembolün işlem gördüğü para birimi. Bir kez tekil uçtan öğrenildiyse o kullanılır,
    /// aksi hâlde borsa uzantısından çıkarılır (BIST için .IS → TRY).
    /// </summary>
    private string CurrencyOf(string symbol)
    {
        // Çevrilmeyecek semboller için kur aramaya gerek yok.
        if (IsNativeQuote(symbol)) return "USD";

        if (_currencies.TryGetValue(symbol, out var known)) return known;

        // Vadeli işlemler (GC=F) USD üzerinden kote edilir.
        if (symbol.EndsWith("=F", StringComparison.OrdinalIgnoreCase)) return "USD";

        // Kripto çiftlerinde karşı para birimi sembolün içindedir: BTC-USD, ETH-EUR...
        // Yalnızca 3 harfli geçerli bir kod kabul edilir (BRK-B, DX-Y.NYB gibi sembolleri elemek için).
        var dash = symbol.LastIndexOf('-');
        if (dash > 0)
        {
            var suffix = symbol[(dash + 1)..];
            if (suffix.Length == 3 && suffix.All(char.IsLetter)) return suffix.ToUpperInvariant();
        }

        var dot = symbol.LastIndexOf('.');
        if (dot < 0) return "USD";

        return symbol[dot..].ToUpperInvariant() switch
        {
            ".IS" => "TRY",
            ".L" => "GBp",
            ".DE" or ".F" or ".PA" or ".AS" or ".MI" or ".MC" or ".BR" or ".LS" or ".VI" or ".HE" or ".IR" => "EUR",
            ".SW" => "CHF",
            ".TO" or ".V" => "CAD",
            ".AX" => "AUD",
            ".HK" => "HKD",
            ".T" => "JPY",
            ".SS" or ".SZ" => "CNY",
            ".KS" or ".KQ" => "KRW",
            ".NS" or ".BO" => "INR",
            ".SA" => "BRL",
            ".ST" => "SEK",
            ".OL" => "NOK",
            ".CO" => "DKK",
            ".WA" => "PLN",
            ".MX" => "MXN",
            ".JO" => "ZAc",
            _ => "USD"
        };
    }

    /// <summary>
    /// Sembol kendi biriminde mi tutulmalı? Katalogda işaretlenenlerin yanı sıra
    /// döviz pariteleri (=X) ve "^" ile başlayan endeksler her hâlükârda çevrilmez.
    /// </summary>
    private bool IsNativeQuote(string symbol) =>
        symbol.StartsWith('^') ||
        symbol.EndsWith("=X", StringComparison.OrdinalIgnoreCase) ||
        _nativeQuoteSymbols.Contains(symbol);

    private static bool IsUsd(string currency) => string.Equals(currency, "USD", StringComparison.OrdinalIgnoreCase);

    /// <summary>Para birimi kodundan Yahoo parite sembolü üretir: TRY → TRY=X, GBp → GBP=X.</summary>
    private static string FxSymbolFor(string currency) => $"{currency.ToUpperInvariant()}=X";

    private void RegisterFailure(string message)
    {
        LastError = message;
        _consecutiveFailures++;

        // Üst üste hatalarda giderek artan bekleme: 10s, 20s, 40s ... en fazla 2 dakika.
        var backoffSeconds = Math.Min(10 * Math.Pow(2, _consecutiveFailures - 1), 120);
        _nextAttemptAt = DateTime.Now.AddSeconds(backoffSeconds);
    }

    /// <summary>Başarısız HTTP yanıtını kullanıcıya gösterilecek bir mesaja çevirir.</summary>
    private static string DescribeHttpError(HttpStatusCode status, string body)
    {
        if (status == HttpStatusCode.TooManyRequests)
            return "Yahoo istek sınırına takıldı (429). Güncelleme yavaşlatıldı.";

        // Yahoo hatayı gövdede açıklar: {"spark":{"error":{"description":"..."}}}
        try
        {
            using var document = JsonDocument.Parse(body);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Object &&
                    property.Value.TryGetProperty("error", out var error) &&
                    error.ValueKind == JsonValueKind.Object &&
                    error.TryGetProperty("description", out var description) &&
                    description.ValueKind == JsonValueKind.String)
                {
                    return $"Sunucu hatası ({(int)status}): {description.GetString()}";
                }
            }
        }
        catch (JsonException)
        {
            // Gövde JSON değilse aşağıdaki genel mesaja düşülür.
        }

        return $"Sunucu hatası ({(int)status}).";
    }

    private static string Describe(Exception ex) => ex switch
    {
        TaskCanceledException => "İstek zaman aşımına uğradı.",
        HttpRequestException => "İnternet bağlantısı kurulamadı.",
        JsonException => "Sunucudan beklenmeyen yanıt geldi.",
        _ => "Fiyat verisi alınamadı."
    };
}
