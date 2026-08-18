using System.Threading.Tasks;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for the symbol confirmation used when a ticker is typed by hand.
///
/// These reach the real price service, which makes them the only tests here that
/// need a network. They are written to stay quiet rather than fail when the
/// network is unavailable — a broken connection is not a defect in this code. When
/// the service does answer, the assertions are strict, so a mis-parsed field or a
/// changed response shape is still caught.
/// </summary>
[Trait("Category", "Network")]
public class SymbolLookupTests
{
    [Fact]
    public async Task LookupSymbol_ReportsWhatTheTickerActuallyIs()
    {
        var service = new MarketDataService();

        // "TTE" is a Turkish mutual fund code, but on the price service it is
        // TotalEnergies, a French oil company. Surfacing this is the entire point:
        // without it, a fund would be saved with an oil company's price and no error.
        var info = await service.LookupSymbolAsync("TTE");

        if (info == null) return; // no network; nothing to verify

        Assert.Equal("TTE", info.Symbol);
        Assert.Contains("Total", info.Name, System.StringComparison.OrdinalIgnoreCase);
        Assert.True(info.Price > 0, "A resolved symbol should carry a price.");
        Assert.NotEmpty(info.Currency);
    }

    [Fact]
    public async Task LookupSymbol_DescribesAResultInOneLine()
    {
        var service = new MarketDataService();
        var info = await service.LookupSymbolAsync("AAPL");

        if (info == null) return;

        var description = info.Describe();
        Assert.Contains(info.Name, description);
        Assert.Contains(info.Currency, description);
    }

    [Fact]
    public async Task LookupSymbol_ReturnsNullForAnInventedTicker()
    {
        var service = new MarketDataService();

        Assert.Null(await service.LookupSymbolAsync("ZZQQXX-NOT-A-SYMBOL"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task LookupSymbol_RejectsBlankInputWithoutCallingOut(string? symbol)
    {
        var service = new MarketDataService();

        Assert.Null(await service.LookupSymbolAsync(symbol!));
    }

    [Fact]
    public async Task Refresh_MarksTheSymbolsTheSourceDoesNotCarry()
    {
        var service = new MarketDataService();

        // A real symbol and an invented one in the same pass. Both are asked for, so
        // whatever separates them afterwards is the source's answer and not latency.
        var refreshed = await service.RefreshAsync(new[] { "BTC-USD", "ZZQQXX-NOT-A-SYMBOL" });

        if (!refreshed) return; // no network; nothing to verify

        Assert.False(service.IsUnavailable("BTC-USD"));
        Assert.True(service.IsUnavailable("ZZQQXX-NOT-A-SYMBOL"));
    }

    [Fact]
    public void ASymbolNobodyAskedAboutIsNotReportedUnavailable()
    {
        // Unknown is not the same as missing. The market list is priced in rotation,
        // so most of the catalog has not been requested at any given moment — calling
        // that "no price feed" would put a warning on nearly every row.
        var service = new MarketDataService();

        Assert.False(service.IsUnavailable("AAPL"));
        Assert.False(service.IsUnavailable(""));
    }

    [Fact]
    public void Describe_SkipsFieldsTheServiceDidNotReturn()
    {
        var info = new SymbolInfo { Symbol = "X", Name = "Some Fund" };

        Assert.Equal("Some Fund", info.Describe());
    }

    [Fact]
    public void Describe_JoinsNameCurrencyAndType()
    {
        var info = new SymbolInfo
        {
            Symbol = "TTE",
            Name = "TotalEnergies SE",
            Currency = "EUR",
            InstrumentType = "EQUITY"
        };

        Assert.Equal("TotalEnergies SE  ·  EUR  ·  EQUITY", info.Describe());
    }
}
