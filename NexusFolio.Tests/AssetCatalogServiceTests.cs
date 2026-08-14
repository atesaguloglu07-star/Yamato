using System.IO;
using System.Linq;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Catalog loading tests. When the catalog is broken the app must not open empty:
/// it falls back to the short list and warns the user.
/// </summary>
public class AssetCatalogServiceTests
{
    private static string WriteCatalog(TempWorkspace workspace, string json)
    {
        var path = Path.Combine(workspace.Root, "assets.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void ValidCatalogIsLoaded()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [
              { "symbol": "THYAO.IS", "name": "Türk Hava Yolları", "category": "Turkish Stocks" },
              { "symbol": "BTC-USD", "name": "Bitcoin", "category": "Crypto" }
            ]
            """);

        var service = new AssetCatalogService(path);

        Assert.Null(service.LoadWarning);
        Assert.Equal(2, service.Definitions.Count);
        Assert.Equal("Türk Hava Yolları", service.Definitions[0].Name);
    }

    [Fact]
    public void SymbolsAreUppercasedAndTrimmed()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [ { "symbol": "  thyao.is  ", "name": "THY", "category": "Turkish Stocks" } ]
            """);

        var service = new AssetCatalogService(path);

        Assert.Equal("THYAO.IS", Assert.Single(service.Definitions).Symbol);
    }

    [Fact]
    public void DuplicateSymbolsAreCollapsed()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [
              { "symbol": "BTC-USD", "name": "Bitcoin", "category": "Crypto" },
              { "symbol": "btc-usd", "name": "Bitcoin Copy", "category": "Crypto" }
            ]
            """);

        var service = new AssetCatalogService(path);

        var definition = Assert.Single(service.Definitions);
        Assert.Equal("Bitcoin", definition.Name); // the first entry wins
    }

    [Fact]
    public void EntriesWithoutASymbolAreDropped()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [
              { "symbol": "", "name": "No symbol", "category": "Turkish Stocks" },
              { "symbol": "AAPL", "name": "Apple", "category": "US Stocks" }
            ]
            """);

        var service = new AssetCatalogService(path);

        Assert.Equal("AAPL", Assert.Single(service.Definitions).Symbol);
    }

    [Fact]
    public void MissingNameAndCategoryAreFilledIn()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """[ { "symbol": "XU100.IS" } ]""");

        var definition = Assert.Single(new AssetCatalogService(path).Definitions);

        Assert.Equal("XU100.IS", definition.Name);
        Assert.Equal("Other", definition.Category);
    }

    [Fact]
    public void MissingFileFallsBackAndWarns()
    {
        var service = new AssetCatalogService(catalogPath: null);

        Assert.NotNull(service.LoadWarning);
        Assert.NotEmpty(service.Definitions);
    }

    [Fact]
    public void BrokenJsonFallsBackAndWarns()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, "{ this is not valid json ");

        var service = new AssetCatalogService(path);

        Assert.NotNull(service.LoadWarning);
        Assert.NotEmpty(service.Definitions);
    }

    [Fact]
    public void EmptyCatalogFallsBackAndWarns()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, "[]");

        var service = new AssetCatalogService(path);

        Assert.NotNull(service.LoadWarning);
        Assert.NotEmpty(service.Definitions);
    }

    [Fact]
    public void NativeQuote_SeparatesSymbolsThatMustNotBeConverted()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [
              { "symbol": "TRY=X", "name": "USD/TRY", "category": "Forex", "quote": "native" },
              { "symbol": "AAPL", "name": "Apple", "category": "US Stocks" }
            ]
            """);

        var service = new AssetCatalogService(path);

        Assert.Equal("TRY=X", Assert.Single(service.NativeQuoteSymbols));
    }

    [Fact]
    public void CreateMarketItems_SetsUnitFromQuoteType()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [
              { "symbol": "TRY=X", "name": "USD/TRY", "category": "Forex", "quote": "native" },
              { "symbol": "AAPL", "name": "Apple", "category": "US Stocks" }
            ]
            """);

        var items = new AssetCatalogService(path).CreateMarketItems();

        Assert.Equal(string.Empty, items.Single(x => x.Symbol == "TRY=X").Unit);
        Assert.Equal("$", items.Single(x => x.Symbol == "AAPL").Unit);
    }

    [Fact]
    public void Categories_AreDistinctAndSorted()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [
              { "symbol": "BTC-USD", "name": "Bitcoin", "category": "Crypto" },
              { "symbol": "ETH-USD", "name": "Ethereum", "category": "Crypto" },
              { "symbol": "AAPL", "name": "Apple", "category": "US Stocks" }
            ]
            """);

        var categories = new AssetCatalogService(path).Categories.ToList();

        Assert.Equal(new[] { "Crypto", "US Stocks" }, categories);
    }

    [Fact]
    public void TheShippedCatalogActuallyLoads()
    {
        // This test breaks if Data/assets.json in the repo gets corrupted.
        var service = new AssetCatalogService();

        Assert.Null(service.LoadWarning);
        Assert.True(service.Definitions.Count > 100, $"Catalog smaller than expected: {service.Definitions.Count}");
        Assert.All(service.Definitions, d => Assert.False(string.IsNullOrWhiteSpace(d.Symbol)));
    }

    [Fact]
    public void TheShippedCatalogUsesEnglishCategories()
    {
        var categories = new AssetCatalogService().Categories.ToList();

        Assert.Equal(
            new[] { "Commodities", "Crypto", "ETF", "Forex", "Funds", "Indices", "Turkish Stocks", "US Stocks" },
            categories.OrderBy(c => c, System.StringComparer.Ordinal));
    }

    [Theory]
    // A sample of the funds added after verifying each one against the live price
    // service. If a symbol is dropped from the catalog by accident, this fails.
    [InlineData("VFIAX", "Funds")]     // Vanguard 500 Index
    [InlineData("FXAIX", "Funds")]     // Fidelity 500 Index
    [InlineData("FCNTX", "Funds")]     // Fidelity Contrafund
    [InlineData("VBTLX", "Funds")]     // Vanguard Total Bond Market
    [InlineData("VTIAX", "Funds")]     // Vanguard Total International
    [InlineData("GMSTR.IS", "ETF")]    // Borsa Istanbul silver ETF
    [InlineData("ZPLIB.IS", "ETF")]    // Ziraat BIST liquid banks
    [InlineData("GLDTR.IS", "ETF")]    // Istanbul gold ETF
    public void TheShippedCatalogContainsTheAddedFunds(string symbol, string category)
    {
        var definition = Assert.Single(
            new AssetCatalogService().Definitions, d => d.Symbol == symbol);

        Assert.Equal(category, definition.Category);
        Assert.False(string.IsNullOrWhiteSpace(definition.Name));
    }

    [Theory]
    // Gold and silver are quoted per troy ounce, but in Turkey they are bought by the
    // gram. These entries price from the ounce contract and divide by grams-per-ounce.
    [InlineData("XAU-GRAM", "GC=F")]
    [InlineData("XAG-GRAM", "SI=F")]
    public void GramMetalsArePricedFromTheOunceContract(string symbol, string source)
    {
        var definition = Assert.Single(new AssetCatalogService().Definitions, d => d.Symbol == symbol);

        Assert.True(definition.IsDerived);
        Assert.Equal(source, definition.Source);
        Assert.Equal(31.1034768m, definition.Divisor);
    }

    [Fact]
    public void DerivedSymbols_ListsOnlyAssetsPricedFromAnother()
    {
        var derived = new AssetCatalogService().DerivedSymbols.ToList();

        Assert.Equal(2, derived.Count);
        Assert.All(derived, d => Assert.True(d.Divisor > 0));
        Assert.All(derived, d => Assert.False(string.IsNullOrWhiteSpace(d.Source)));
    }

    [Fact]
    public void AnOrdinaryAssetIsNotDerived()
    {
        var apple = Assert.Single(new AssetCatalogService().Definitions, d => d.Symbol == "AAPL");

        Assert.False(apple.IsDerived);
        Assert.Null(apple.Source);
    }

    [Theory]
    // Companies that listed on Borsa Istanbul recently. They were missing entirely
    // until the catalog was widened, so an IPO could not be found by searching —
    // you had to know its ticker by heart.
    [InlineData("BINBN.IS")]   // listed 2024-10-11
    [InlineData("GRTHO.IS")]   // listed 2024-03-21
    [InlineData("OBAMS.IS")]   // listed 2024-03-01
    [InlineData("ALVES.IS")]   // listed 2024-02-29
    public void RecentlyListedCompaniesAreInTheCatalog(string symbol)
    {
        var definition = Assert.Single(new AssetCatalogService().Definitions, d => d.Symbol == symbol);

        Assert.Equal("Turkish Stocks", definition.Category);
        Assert.False(string.IsNullOrWhiteSpace(definition.Name));
    }

    [Theory]
    [InlineData("XHARZ.IS")]   // BIST IPO index
    [InlineData("XUTUM.IS")]   // BIST all shares
    public void MarketWideIndicesAreNotConvertedToDollars(string symbol)
    {
        // Index points are not a monetary amount; dividing them by a rate is nonsense.
        var definition = Assert.Single(new AssetCatalogService().Definitions, d => d.Symbol == symbol);

        Assert.True(definition.IsNativeQuote);
        Assert.Equal("Indices", definition.Category);
    }

    [Fact]
    public void TheCatalogCoversMostOfBorsaIstanbul()
    {
        var turkish = new AssetCatalogService().Definitions
            .Where(d => d.Category == "Turkish Stocks").ToList();

        Assert.True(turkish.Count > 500, $"Expected most of the market, found {turkish.Count}");
        Assert.All(turkish, d => Assert.EndsWith(".IS", d.Symbol));
        Assert.All(turkish, d => Assert.False(string.IsNullOrWhiteSpace(d.Name)));
    }

    [Fact]
    public void NoNameWasLeftDanglingByTheCleanup()
    {
        // Stripping legal suffixes ("... SANAYİ VE TİCARET A.Ş.") can leave a trailing
        // conjunction behind, which reads as an unfinished sentence in the table.
        var names = new AssetCatalogService().Definitions.Select(d => d.Name).ToList();

        Assert.All(names, n => Assert.False(
            n.EndsWith(" ve", System.StringComparison.OrdinalIgnoreCase) ||
            n.EndsWith(" ile", System.StringComparison.OrdinalIgnoreCase),
            $"Name ends with a dangling conjunction: {n}"));
    }

    [Fact]
    public void TheFundsCategoryIsNotEmpty()
    {
        var funds = new AssetCatalogService().Definitions.Where(d => d.Category == "Funds").ToList();

        Assert.True(funds.Count >= 20, $"Expected at least 20 funds, found {funds.Count}");
        Assert.All(funds, f => Assert.False(string.IsNullOrWhiteSpace(f.Name)));
    }
}
