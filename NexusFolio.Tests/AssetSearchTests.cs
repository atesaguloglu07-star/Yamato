using System.Collections.Generic;
using System.Linq;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Search tests. The critical part is diacritics: many catalog entries are Turkish
/// companies, and people type their names without accents. "sisecam" has to find
/// "Şişecam", "isbank" has to find "İş Bankası".
/// </summary>
public class AssetSearchTests
{
    private static readonly List<AssetDefinition> Catalog = new()
    {
        new() { Symbol = "SISE.IS", Name = "Şişecam", Category = "Turkish Stocks" },
        new() { Symbol = "ISCTR.IS", Name = "İş Bankası", Category = "Turkish Stocks" },
        new() { Symbol = "THYAO.IS", Name = "Türk Hava Yolları", Category = "Turkish Stocks" },
        new() { Symbol = "ASELS.IS", Name = "Aselsan", Category = "Turkish Stocks" },
        new() { Symbol = "GC=F", Name = "Gold", Category = "Commodities" },
        new() { Symbol = "BTC-USD", Name = "Bitcoin", Category = "Crypto" },
        new() { Symbol = "AAPL", Name = "Apple", Category = "US Stocks" }
    };

    [Theory]
    [InlineData("Şişecam", "sisecam")]
    [InlineData("İş Bankası", "is bankasi")]
    [InlineData("Altın", "altin")]
    [InlineData("Türk Hava Yolları", "turk hava yollari")]
    [InlineData("ÇĞÖÜ", "cgou")]
    [InlineData("Iıİi", "iiii")]
    public void Normalize_FlattensDiacritics(string input, string expected)
    {
        Assert.Equal(expected, AssetSearch.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Normalize_ReturnsEmptyForBlankInput(string? input)
    {
        Assert.Equal(string.Empty, AssetSearch.Normalize(input));
    }

    [Fact]
    public void Normalize_IgnoresSurroundingWhitespace()
    {
        Assert.Equal("aselsan", AssetSearch.Normalize("  Aselsan  "));
    }

    [Theory]
    [InlineData("sisecam")]
    [InlineData("SISECAM")]
    [InlineData("Şişecam")]
    [InlineData("sise")]
    public void Find_MatchesAccentedNamesHoweverTheyAreTyped(string query)
    {
        var results = AssetSearch.Find(Catalog, query, 10);
        Assert.Contains(results, r => r.Symbol == "SISE.IS");
    }

    [Fact]
    public void Find_MatchesPlainAsciiQuery()
    {
        var results = AssetSearch.Find(Catalog, "Aselsan", 10);
        Assert.Equal("ASELS.IS", Assert.Single(results).Symbol);
    }

    [Fact]
    public void Find_SymbolPrefixOutranksNamePrefix()
    {
        var catalog = new List<AssetDefinition>
        {
            new() { Symbol = "XYZ", Name = "Aselsan Holding", Category = "Turkish Stocks" },
            new() { Symbol = "ASELS.IS", Name = "Zeta", Category = "Turkish Stocks" }
        };

        var results = AssetSearch.Find(catalog, "asel", 10);

        Assert.Equal("ASELS.IS", results[0].Symbol);
        Assert.Equal("XYZ", results[1].Symbol);
    }

    [Fact]
    public void Find_NamePrefixOutranksMidStringMatch()
    {
        var catalog = new List<AssetDefinition>
        {
            new() { Symbol = "AAA", Name = "Global Bitcoin Fund", Category = "ETF" },
            new() { Symbol = "ZZZ", Name = "Bitcoin", Category = "Crypto" }
        };

        var results = AssetSearch.Find(catalog, "bitcoin", 10);

        Assert.Equal("ZZZ", results[0].Symbol);
        Assert.Equal("AAA", results[1].Symbol);
    }

    [Fact]
    public void Find_MatchesOnCategoryToo()
    {
        var results = AssetSearch.Find(Catalog, "crypto", 10);
        Assert.Equal("BTC-USD", Assert.Single(results).Symbol);
    }

    [Fact]
    public void Find_EmptyQueryPreservesCatalogOrder()
    {
        var results = AssetSearch.Find(Catalog, "", 3);

        Assert.Equal(3, results.Count);
        Assert.Equal(Catalog.Take(3).Select(x => x.Symbol), results.Select(x => x.Symbol));
    }

    [Fact]
    public void Find_RespectsTheLimit()
    {
        var results = AssetSearch.Find(Catalog, "is", 2);
        Assert.Equal(2, results.Count);
    }

    [Fact]
    public void Find_ReturnsEmptyWhenNothingMatches()
    {
        Assert.Empty(AssetSearch.Find(Catalog, "no-such-thing", 10));
    }

    [Fact]
    public void Matches_EmptyQueryAcceptsEverything()
    {
        Assert.True(AssetSearch.Matches("Şişecam", string.Empty));
    }

    [Fact]
    public void Matches_WorksWithANormalizedQuery()
    {
        Assert.True(AssetSearch.Matches("Şişecam", AssetSearch.Normalize("sisecam")));
        Assert.False(AssetSearch.Matches("Şişecam", AssetSearch.Normalize("aselsan")));
    }
}
