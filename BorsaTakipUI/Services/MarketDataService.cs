using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace BorsaTakipUI.Services;

public class MarketDataService
{
    private readonly HttpClient _httpClient;
    private decimal _usdToTryRate = 0;
    private DateTime _lastRateFetch = DateTime.MinValue;
    private readonly Dictionary<string, decimal> _priceCache = new();

    public MarketDataService()
    {
        _httpClient = new HttpClient();
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");
    }

    private async Task<decimal> GetUsdToTryRateAsync()
    {
        if ((DateTime.Now - _lastRateFetch).TotalMinutes < 5 && _usdToTryRate > 0)
        {
            return _usdToTryRate;
        }
        
        try
        {
            string url = "https://query1.finance.yahoo.com/v8/finance/chart/TRY=X?interval=1d";
            var response = await _httpClient.GetAsync(url);
            response.EnsureSuccessStatusCode();
            var jsonString = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(jsonString);
            var regularMarketPrice = document.RootElement.GetProperty("chart").GetProperty("result")[0].GetProperty("meta").GetProperty("regularMarketPrice").GetDecimal();
            
            _usdToTryRate = regularMarketPrice;
            _lastRateFetch = DateTime.Now;
            return _usdToTryRate;
        }
        catch
        {
            // If failed, return a default realistic fallback rate if cache is empty
            return _usdToTryRate > 0 ? _usdToTryRate : 33.5m; 
        }
    }

    public async Task<Dictionary<string, decimal>> GetBulkPricesAsync(IEnumerable<string> symbols)
    {
        var result = new Dictionary<string, decimal>();
        var symbolsList = new List<string>(symbols);
        if (symbolsList.Count == 0) return result;

        try
        {
            string symbolsQuery = string.Join(",", symbolsList);
            string url = $"https://query1.finance.yahoo.com/v8/finance/spark?symbols={symbolsQuery}";
            
            var response = await _httpClient.GetAsync(url);
            response.EnsureSuccessStatusCode();

            var jsonString = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(jsonString);
            
            var root = document.RootElement;
            foreach (var property in root.EnumerateObject())
            {
                var symbol = property.Name;
                var data = property.Value;
                
                decimal price = 0;
                if (data.TryGetProperty("close", out var closeArray) && closeArray.GetArrayLength() > 0)
                {
                    price = closeArray[closeArray.GetArrayLength() - 1].GetDecimal();
                }
                else if (data.TryGetProperty("previousClose", out var prevClose))
                {
                    price = prevClose.GetDecimal();
                }

                if (price > 0)
                {
                    if (symbol.EndsWith(".IS"))
                    {
                        var usdRate = await GetUsdToTryRateAsync();
                        if (usdRate > 0) price /= usdRate;
                    }
                    result[symbol] = price;
                    _priceCache[symbol] = price;
                }
            }
        }
        catch
        {
            foreach (var sym in symbolsList)
            {
                if (_priceCache.TryGetValue(sym, out var cached))
                {
                    result[sym] = cached;
                }
                else
                {
                    result[sym] = 0;
                }
            }
        }
        
        return result;
    }

    public async Task<decimal> GetCurrentPriceAsync(string symbol)
    {
        try
        {
            string url = $"https://query1.finance.yahoo.com/v8/finance/chart/{symbol}?interval=1d";
            var response = await _httpClient.GetAsync(url);
            response.EnsureSuccessStatusCode();

            var jsonString = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(jsonString);
            
            var root = document.RootElement;
            var chart = root.GetProperty("chart");
            var result = chart.GetProperty("result")[0];
            var meta = result.GetProperty("meta");
            
            var regularMarketPrice = meta.GetProperty("regularMarketPrice").GetDecimal();
            
            // Check currency. If it's TRY, convert to USD
            if (meta.TryGetProperty("currency", out var currencyElement))
            {
                var currency = currencyElement.GetString();
                if (currency == "TRY")
                {
                    var usdRate = await GetUsdToTryRateAsync();
                    if (usdRate > 0)
                    {
                        regularMarketPrice /= usdRate;
                    }
                }
            }

            _priceCache[symbol] = regularMarketPrice;
            return regularMarketPrice;
        }
        catch (Exception)
        {
            // Fallback for errors: return last known good value from cache
            if (_priceCache.TryGetValue(symbol, out var cachedPrice))
            {
                return cachedPrice;
            }
            // If nothing in cache, return 0 or average initial fallback
            return 0;
        }
    }
}
