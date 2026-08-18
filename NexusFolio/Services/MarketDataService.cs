using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NexusFolio.Services;

/// <summary>
/// Cached price information for a single symbol. Prices are always in USD.
/// </summary>
public class Quote
{
    public string Symbol { get; init; } = string.Empty;
    public decimal Price { get; set; }
    public decimal PreviousClose { get; set; }
    public string Currency { get; set; } = "USD";

    /// <summary>When this app last fetched the price.</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// When the price itself was last traded, according to the source.
    ///
    /// Not the same as <see cref="UpdatedAt"/>, and the gap between them is the
    /// whole point: Yahoo delays Borsa Istanbul by around half an hour, so a price
    /// fetched a second ago can be 36 minutes old. Crypto, US equities and FX come
    /// through live. Without this the app reported a stale figure with exactly the
    /// same confidence as a live one, and the only way to notice was to compare it
    /// against a broker's screen.
    ///
    /// MinValue when the source did not say.
    /// </summary>
    public DateTime MarketTime { get; set; } = DateTime.MinValue;

    public bool HasMarketTime => MarketTime != DateTime.MinValue;

    /// <summary>
    /// How far behind the traded price is, in minutes. 0 when unknown or live.
    ///
    /// Clamped at zero: a source clock a few seconds ahead of this machine's would
    /// otherwise produce a negative "delay", which is not a thing.
    /// </summary>
    public int DelayMinutes =>
        HasMarketTime ? Math.Max(0, (int)(DateTime.Now - MarketTime).TotalMinutes) : 0;

    public decimal DailyChange => PreviousClose > 0 ? Price - PreviousClose : 0;
    public decimal DailyChangePercentage => PreviousClose > 0 ? (Price - PreviousClose) / PreviousClose * 100 : 0;
}

/// <summary>
/// What the data source says a symbol actually is. Used to confirm a hand-typed
/// symbol before it is saved, so a wrong match cannot pass unnoticed.
/// </summary>
public class SymbolInfo
{
    public string Symbol { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Currency { get; init; } = string.Empty;
    public string InstrumentType { get; init; } = string.Empty;
    public decimal Price { get; init; }

    /// <summary>One-line description for the dialog: "TotalEnergies SE · EUR · EQUITY".</summary>
    public string Describe()
    {
        var parts = new List<string> { Name };
        if (Currency.Length > 0) parts.Add(Currency);
        if (InstrumentType.Length > 0) parts.Add(InstrumentType);
        return string.Join("  ·  ", parts);
    }
}

/// <summary>
/// Service that fetches all market data in one bulk request, converts it to USD and caches it.
///
/// Important: one request per symbol gets rate-limited by Yahoo very quickly (HTTP 429)
/// and the data goes stale silently. So every symbol (market list + portfolio + alarms)
/// is collected at once and fetched from a single endpoint in batches.
/// </summary>
public class MarketDataService
{
    // The Yahoo spark endpoint accepts at most 20 symbols per request; beyond that it returns HTTP 400.
    private const int BatchSize = 20;
    private const int MaxFallbackPerRefresh = 6;
    private static readonly TimeSpan FallbackCooldown = TimeSpan.FromMinutes(10);

    private readonly HttpClient _httpClient;
    private readonly ConcurrentDictionary<string, Quote> _quotes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _currencies = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, decimal> _fxRates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _fallbackCooldown = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _nativeQuoteSymbols = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Symbols the source was asked for and had nothing to give.
    ///
    /// This is the difference between "its turn has not come round yet" and "this
    /// will never arrive". The market list is priced in rotation, so an empty price
    /// cell means either — and the two need to look different on screen, because one
    /// of them is the user's problem to solve and the other is just latency.
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> _unavailable = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Symbol → the symbol it is priced from, and the unit divisor.</summary>
    private readonly ConcurrentDictionary<string, (string Source, decimal Divisor)> _derived =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private int _consecutiveFailures;
    private DateTime _nextAttemptAt = DateTime.MinValue;

    /// <summary>When prices were last refreshed successfully. DateTime.MinValue = no data ever received.</summary>
    public DateTime LastSuccessfulUpdate { get; private set; } = DateTime.MinValue;

    /// <summary>Error from the last attempt, shown to the user. Null when the attempt succeeded.</summary>
    public string? LastError { get; private set; }

    /// <summary>Current USD/TRY rate. 0 when unknown.</summary>
    public decimal UsdTryRate => _fxRates.TryGetValue("TRY", out var r) ? r : 0m;

    public MarketDataService()
    {
        _httpClient = new HttpClient
        {
            // A bulk request is slower than a single symbol; 15s is a reasonable ceiling.
            Timeout = TimeSpan.FromSeconds(15)
        };
        _httpClient.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0 Safari/537.36");
        _httpClient.DefaultRequestHeaders.Add("Accept", "application/json");
    }

    /// <summary>
    /// Registers symbols that must be kept in their own unit rather than converted to USD.
    /// Index points (XU100.IS, ^GSPC) and currency pairs are not monetary amounts;
    /// dividing them by an exchange rate produces a meaningless number.
    /// </summary>
    public void RegisterNativeQuoteSymbols(IEnumerable<string> symbols)
    {
        foreach (var symbol in symbols.Where(s => !string.IsNullOrWhiteSpace(s)))
            _nativeQuoteSymbols.Add(symbol.Trim().ToUpperInvariant());
    }

    /// <summary>
    /// Registers symbols priced from another symbol in a different unit.
    ///
    /// Gold and silver are quoted per troy ounce, but in Turkey they are bought and
    /// held by the gram. Storing a gram holding as a fraction of an ounce
    /// (0.10 g = 0.0032151 oz) is technically correct and practically unusable, so
    /// "gram gold" is its own asset priced at the ounce contract divided by 31.1035.
    /// </summary>
    public void RegisterDerivedSymbols(IEnumerable<(string Symbol, string Source, decimal Divisor)> derived)
    {
        foreach (var (symbol, source, divisor) in derived)
        {
            if (string.IsNullOrWhiteSpace(symbol) || string.IsNullOrWhiteSpace(source) || divisor <= 0) continue;

            _derived[symbol.Trim().ToUpperInvariant()] =
                (source.Trim().ToUpperInvariant(), divisor);
        }
    }

    /// <summary>Computes a derived symbol's quote from its source, if the source has one.</summary>
    private void DeriveQuote(string symbol)
    {
        if (!_derived.TryGetValue(symbol, out var rule)) return;
        if (!_quotes.TryGetValue(rule.Source, out var source) || source.Price <= 0) return;

        var quote = _quotes.GetOrAdd(symbol, s => new Quote { Symbol = s });
        quote.Price = source.Price / rule.Divisor;
        quote.PreviousClose = source.PreviousClose / rule.Divisor;
        quote.Currency = source.Currency;
        quote.UpdatedAt = source.UpdatedAt;

        // Gram gold is exactly as fresh as the ounce contract it is divided from.
        quote.MarketTime = source.MarketTime;
    }

    /// <summary>Returns the cached price in USD; false when the symbol was never resolved.</summary>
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
    /// True when a completed pass asked for this symbol and the source carried no
    /// price for it. A symbol that has simply not been requested yet is not
    /// unavailable — it is unknown, and reports false.
    /// </summary>
    public bool IsUnavailable(string symbol) =>
        !string.IsNullOrWhiteSpace(symbol) && _unavailable.ContainsKey(symbol.Trim());

    /// <summary>
    /// Records which of the symbols just requested the source actually carries.
    ///
    /// Only called after a pass in which every batch came back. A symbol sitting in
    /// a batch that failed was never really asked, and marking it "not carried"
    /// would hang a warning on a holding whose price is fine and arrives next pass.
    /// </summary>
    private void MarkAvailability(
        IEnumerable<string> requested,
        IReadOnlyDictionary<string, (decimal Price, decimal PreviousClose, DateTime TradedAt)> raw)
    {
        foreach (var symbol in requested)
        {
            // A derived symbol is only as available as the contract it is priced from.
            var source = _derived.TryGetValue(symbol, out var rule) ? rule.Source : symbol;

            var carried = raw.ContainsKey(source) ||
                          (_quotes.TryGetValue(symbol, out var quote) && quote.Price > 0);

            if (carried) _unavailable.TryRemove(symbol, out _);
            else _unavailable[symbol] = 0;
        }
    }

    /// <summary>
    /// Refreshes every given symbol in a single pass. A second pass never starts while one
    /// is running, and repeated failures apply an increasing backoff.
    /// </summary>
    /// <param name="force">When true the post-failure backoff is ignored (used by manual refresh).</param>
    /// <returns>True when at least one symbol could be refreshed.</returns>
    public async Task<bool> RefreshAsync(IEnumerable<string> symbols, bool force = false)
    {
        var requested = symbols
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (requested.Count == 0) return true;

        // Derived symbols have no quote of their own; their source is fetched instead
        // and the price is divided afterwards (gram gold from an ounce contract).
        var wanted = requested
            .Select(s => _derived.TryGetValue(s, out var d) ? d.Source : s)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Skip this pass if the previous one is still running (prevents request pile-up).
        if (!await _refreshLock.WaitAsync(0)) return false;

        try
        {
            if (!force && DateTime.Now < _nextAttemptAt) return false;

            // A manual refresh also gives temporarily blocked symbols another chance.
            if (force) _fallbackCooldown.Clear();

            // 1) Add the currency pairs needed alongside the requested symbols (e.g. TRY=X for Turkish stocks).
            var request = new List<string>(wanted);
            foreach (var currency in wanted.Select(CurrencyOf).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (IsUsd(currency)) continue;
                var pair = FxSymbolFor(currency);
                if (!request.Contains(pair, StringComparer.OrdinalIgnoreCase)) request.Add(pair);
            }

            // 2) Fetch in bulk, in batches.
            var raw = new Dictionary<string, (decimal Price, decimal PreviousClose, DateTime TradedAt)>(StringComparer.OrdinalIgnoreCase);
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

            // 3) Update the rates first; converting stock prices depends on them.
            foreach (var kv in raw.Where(kv => kv.Key.EndsWith("=X", StringComparison.OrdinalIgnoreCase)))
            {
                if (kv.Value.Price > 0) _fxRates[kv.Key[..^2]] = kv.Value.Price;
            }

            // 4) Convert prices to USD and write them to the cache.
            var resolved = 0;
            foreach (var symbol in wanted)
            {
                if (raw.TryGetValue(symbol, out var v) && v.Price > 0 &&
                    StoreQuote(symbol, v.Price, v.PreviousClose, v.TradedAt))
                {
                    resolved++;
                }
            }

            // 5) A limited number of single fallback requests for symbols the bulk endpoint skipped.
            //    (Newly added or differently spelled symbols get resolved here, along with their currency.)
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

            // 6) Derive the symbols that are expressed in another unit of their source.
            foreach (var symbol in requested) DeriveQuote(symbol);

            if (resolved > 0)
            {
                // 7) Record which of these symbols the source simply does not carry, so
                //    the screens can say so instead of showing an empty cell forever.
                if (failedBatches == 0) MarkAvailability(requested, raw);

                LastSuccessfulUpdate = DateTime.Now;
                _consecutiveFailures = 0;
                _nextAttemptAt = DateTime.MinValue;
                LastError = failedBatches > 0 && failedBatches < totalBatches
                    ? "Some symbols could not be refreshed."
                    : null;
                return true;
            }

            RegisterFailure(LastError ?? "Could not retrieve price data.");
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
    /// Price for a single symbol. Checks the cache first, then issues a single request.
    /// Meant for use outside the bulk refresh flow (e.g. validating a dialog).
    /// </summary>
    public async Task<decimal> GetCurrentPriceAsync(string symbol)
    {
        if (TryGetPrice(symbol, out var cached)) return cached;
        await FetchSingleAsync(symbol.Trim().ToUpperInvariant());
        return TryGetPrice(symbol, out var fetched) ? fetched : 0m;
    }

    // --- Network layer -----------------------------------------------------

    private async Task<Dictionary<string, (decimal Price, decimal PreviousClose, DateTime TradedAt)>?> FetchSparkBatchAsync(IEnumerable<string> batch)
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

            var result = new Dictionary<string, (decimal, decimal, DateTime)>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                var (price, tradedAt) = LastCloseOf(property.Value);
                var previousClose = property.Value.TryGetProperty("previousClose", out var prev) && prev.ValueKind == JsonValueKind.Number
                    ? prev.GetDecimal()
                    : 0m;

                // Falling back to the previous close means the figure is yesterday's,
                // so the traded time from today's (empty) series would be a lie.
                if (price <= 0)
                {
                    price = previousClose;
                    tradedAt = DateTime.MinValue;
                }

                if (price > 0) result[property.Name] = (price, previousClose, tradedAt);
            }

            return result;
        }
        catch (Exception ex)
        {
            LastError = Describe(ex);
            return null;
        }
    }

    /// <summary>
    /// The last valid (non-null) value in the close array, and when it traded.
    ///
    /// The timestamp comes from the matching index rather than the end of the array:
    /// the two run in parallel and the last few closes are often null — a market that
    /// has just closed, or a five-minute bucket with no trades in it. Reading the
    /// final timestamp would date a price to a minute it did not trade in.
    /// </summary>
    private static (decimal Price, DateTime TradedAt) LastCloseOf(JsonElement data)
    {
        if (!data.TryGetProperty("close", out var closes) || closes.ValueKind != JsonValueKind.Array)
            return (0m, DateTime.MinValue);

        data.TryGetProperty("timestamp", out var timestamps);
        var hasTimes = timestamps.ValueKind == JsonValueKind.Array;

        for (var i = closes.GetArrayLength() - 1; i >= 0; i--)
        {
            if (closes[i].ValueKind != JsonValueKind.Number) continue;

            var tradedAt = DateTime.MinValue;

            if (hasTimes && i < timestamps.GetArrayLength() && timestamps[i].ValueKind == JsonValueKind.Number)
                tradedAt = DateTimeOffset.FromUnixTimeSeconds(timestamps[i].GetInt64()).LocalDateTime;

            return (closes[i].GetDecimal(), tradedAt);
        }

        return (0m, DateTime.MinValue);
    }

    /// <summary>
    /// The single-symbol chart endpoint. Unlike the bulk one it also reports the currency,
    /// so an unknown symbol's rate never has to be guessed again.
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
                // An invalid symbol returns 404; that is not a connection error, so it passes silently.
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

            // This endpoint states the traded time outright, which is the same figure
            // the bulk one has to be read out of its timestamp array.
            var tradedAt = meta.TryGetProperty("regularMarketTime", out var t) && t.ValueKind == JsonValueKind.Number
                ? DateTimeOffset.FromUnixTimeSeconds(t.GetInt64()).LocalDateTime
                : DateTime.MinValue;

            return price > 0 && StoreQuote(symbol, price, previousClose, tradedAt);
        }
        catch (Exception ex)
        {
            LastError = Describe(ex);
            return false;
        }
    }

    /// <summary>
    /// Asks Yahoo what a symbol actually is, without storing anything.
    ///
    /// This exists because a wrong match is silent and expensive. "TTE" is a
    /// Turkish mutual fund code, but on Yahoo it resolves to TotalEnergies SE — a
    /// French oil company. Someone adding their fund by hand would get a real
    /// price for the wrong instrument and never see an error. The dialog shows
    /// this result so the mismatch is visible before anything is saved.
    /// </summary>
    public async Task<SymbolInfo?> LookupSymbolAsync(string symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return null;

        var trimmed = symbol.Trim().ToUpperInvariant();
        var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(trimmed)}?interval=1d";

        try
        {
            using var response = await _httpClient.GetAsync(url);
            if (!response.IsSuccessStatusCode) return null;

            var json = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(json);

            var result = document.RootElement.GetProperty("chart").GetProperty("result");
            if (result.GetArrayLength() == 0) return null;

            var meta = result[0].GetProperty("meta");

            return new SymbolInfo
            {
                Symbol = trimmed,
                Name = Text(meta, "longName") ?? Text(meta, "shortName") ?? trimmed,
                Currency = Text(meta, "currency") ?? string.Empty,
                InstrumentType = Text(meta, "instrumentType") ?? string.Empty,
                Price = meta.TryGetProperty("regularMarketPrice", out var p) && p.ValueKind == JsonValueKind.Number
                    ? p.GetDecimal()
                    : 0m
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // --- Conversion and cache ---------------------------------------------

    /// <summary>Converts a raw price in local currency to USD and writes it to the cache.</summary>
    /// <param name="tradedAt">When the source says the price traded, or MinValue.</param>
    private bool StoreQuote(string symbol, decimal rawPrice, decimal rawPreviousClose, DateTime tradedAt)
    {
        var currency = CurrencyOf(symbol);
        var factor = 1m;

        // The rate itself (TRY=X) and index points are not converted; they are not monetary amounts.
        if (!IsNativeQuote(symbol) && !IsUsd(currency))
        {
            // Subunits such as GBp/ZAc are one hundredth of the main unit.
            var isMinorUnit = currency is "GBp" or "ZAc" or "ILA";
            var majorCurrency = currency.ToUpperInvariant();

            if (!_fxRates.TryGetValue(majorCurrency, out var rate) || rate <= 0)
            {
                // The rate is not known yet: skip this pass rather than corrupting the old value.
                return false;
            }

            factor = (isMinorUnit ? 0.01m : 1m) / rate;
        }

        var quote = _quotes.GetOrAdd(symbol, s => new Quote { Symbol = s });
        quote.Price = rawPrice * factor;
        quote.PreviousClose = rawPreviousClose * factor;
        quote.Currency = currency;
        quote.UpdatedAt = DateTime.Now;
        quote.MarketTime = tradedAt;
        _fallbackCooldown.TryRemove(symbol, out _);
        return true;
    }

    /// <summary>
    /// What currency a symbol actually trades in, for callers outside the conversion
    /// path. Everything is displayed in USD, so this is how the rest of the app can
    /// tell that a holding's dollar value moves with an exchange rate as well as with
    /// its own price.
    /// </summary>
    public string CurrencyOfSymbol(string symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return "USD";

        var trimmed = symbol.Trim().ToUpperInvariant();

        // A derived asset trades in whatever its source does: gram gold follows the
        // ounce contract, which is quoted in dollars.
        if (_derived.TryGetValue(trimmed, out var rule)) trimmed = rule.Source;

        return CurrencyOf(trimmed);
    }

    /// <summary>Live rate for a currency, in units per USD. 0 when unknown.</summary>
    public decimal RateFor(string currency) =>
        string.IsNullOrWhiteSpace(currency) || IsUsd(currency)
            ? 1m
            : _fxRates.TryGetValue(currency.ToUpperInvariant(), out var rate) ? rate : 0m;

    /// <summary>
    /// The currency a symbol trades in. Once learned from the single endpoint that value is
    /// used; otherwise it is derived from the exchange suffix (.IS → TRY for Borsa Istanbul).
    /// </summary>
    private string CurrencyOf(string symbol)
    {
        // No need to look up a rate for symbols that are never converted.
        if (IsNativeQuote(symbol)) return "USD";

        if (_currencies.TryGetValue(symbol, out var known)) return known;

        // Futures (GC=F) are quoted in USD.
        if (symbol.EndsWith("=F", StringComparison.OrdinalIgnoreCase)) return "USD";

        // For crypto pairs the quote currency is part of the symbol: BTC-USD, ETH-EUR...
        // Only a valid 3-letter code is accepted (to rule out symbols like BRK-B or DX-Y.NYB).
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
    /// Should the symbol stay in its own unit? Beyond the ones flagged in the catalog,
    /// currency pairs (=X) and indices starting with "^" are never converted.
    /// </summary>
    private bool IsNativeQuote(string symbol) =>
        symbol.StartsWith('^') ||
        symbol.EndsWith("=X", StringComparison.OrdinalIgnoreCase) ||
        _nativeQuoteSymbols.Contains(symbol);

    private static bool IsUsd(string currency) => string.Equals(currency, "USD", StringComparison.OrdinalIgnoreCase);

    /// <summary>Builds a Yahoo pair symbol from a currency code: TRY → TRY=X, GBp → GBP=X.</summary>
    private static string FxSymbolFor(string currency) => $"{currency.ToUpperInvariant()}=X";

    private void RegisterFailure(string message)
    {
        LastError = message;
        _consecutiveFailures++;

        // Backoff grows with consecutive failures: 10s, 20s, 40s ... capped at 2 minutes.
        var backoffSeconds = Math.Min(10 * Math.Pow(2, _consecutiveFailures - 1), 120);
        _nextAttemptAt = DateTime.Now.AddSeconds(backoffSeconds);
    }

    /// <summary>Turns a failed HTTP response into a message that can be shown to the user.</summary>
    private static string DescribeHttpError(HttpStatusCode status, string body)
    {
        if (status == HttpStatusCode.TooManyRequests)
            return "Hit Yahoo's request limit (429). Refresh has been slowed down.";

        // Yahoo describes the error in the body: {"spark":{"error":{"description":"..."}}}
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
                    return $"Server error ({(int)status}): {description.GetString()}";
                }
            }
        }
        catch (JsonException)
        {
            // If the body is not JSON we fall through to the generic message below.
        }

        return $"Server error ({(int)status}).";
    }

    private static string Describe(Exception ex) => ex switch
    {
        TaskCanceledException => "The request timed out.",
        HttpRequestException => "Could not reach the internet.",
        JsonException => "Unexpected response from the server.",
        _ => "Could not retrieve price data."
    };
}
