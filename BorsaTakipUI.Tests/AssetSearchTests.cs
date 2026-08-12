using System.Collections.Generic;
using System.Linq;
using BorsaTakipUI.Services;
using Xunit;

namespace BorsaTakipUI.Tests;

/// <summary>
/// Arama testleri. Kritik nokta Türkçe: kullanıcı klavyeden "sisecam" yazdığında
/// "Şişecam" bulunmalı, "isbank" yazdığında "İş Bankası" bulunmalı.
/// </summary>
public class AssetSearchTests
{
    private static readonly List<AssetDefinition> Catalog = new()
    {
        new() { Symbol = "SISE.IS", Name = "Şişecam", Category = "BİST" },
        new() { Symbol = "ISCTR.IS", Name = "İş Bankası", Category = "BİST" },
        new() { Symbol = "THYAO.IS", Name = "Türk Hava Yolları", Category = "BİST" },
        new() { Symbol = "ASELS.IS", Name = "Aselsan", Category = "BİST" },
        new() { Symbol = "GC=F", Name = "Altın (Gold)", Category = "Emtia" },
        new() { Symbol = "BTC-USD", Name = "Bitcoin", Category = "Kripto" },
        new() { Symbol = "AAPL", Name = "Apple", Category = "ABD Hisseleri" }
    };

    [Theory]
    [InlineData("Şişecam", "sisecam")]
    [InlineData("İş Bankası", "is bankasi")]
    [InlineData("Altın", "altin")]
    [InlineData("Türk Hava Yolları", "turk hava yollari")]
    [InlineData("ÇĞÖÜ", "cgou")]
    [InlineData("Iıİi", "iiii")]
    public void Normalize_TurkceHarfleriSadelestirir(string input, string expected)
    {
        Assert.Equal(expected, AssetSearch.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Normalize_BosDegerleriBosDondurur(string? input)
    {
        Assert.Equal(string.Empty, AssetSearch.Normalize(input));
    }

    [Fact]
    public void Normalize_BastakiSondakiBoslugaTakilmaz()
    {
        Assert.Equal("aselsan", AssetSearch.Normalize("  Aselsan  "));
    }

    [Theory]
    [InlineData("sisecam")]
    [InlineData("SISECAM")]
    [InlineData("Şişecam")]
    [InlineData("sise")]
    public void Find_TurkceIsimFarkliYazimlarlaBulunur(string query)
    {
        var results = AssetSearch.Find(Catalog, query, 10);
        Assert.Contains(results, r => r.Symbol == "SISE.IS");
    }

    [Fact]
    public void Find_AksanliAramaAksansizIsmiDeBulur()
    {
        var results = AssetSearch.Find(Catalog, "Aselsan", 10);
        Assert.Equal("ASELS.IS", Assert.Single(results).Symbol);
    }

    [Fact]
    public void Find_SembolleBaslayanIsimleBaslayandanOnceGelir()
    {
        var catalog = new List<AssetDefinition>
        {
            new() { Symbol = "XYZ", Name = "Aselsan Holding", Category = "BİST" },
            new() { Symbol = "ASELS.IS", Name = "Zeta", Category = "BİST" }
        };

        var results = AssetSearch.Find(catalog, "asel", 10);

        Assert.Equal("ASELS.IS", results[0].Symbol);
        Assert.Equal("XYZ", results[1].Symbol);
    }

    [Fact]
    public void Find_IsimleBaslayanOrtadaGecenden_OnceGelir()
    {
        var catalog = new List<AssetDefinition>
        {
            new() { Symbol = "AAA", Name = "Global Bitcoin Fonu", Category = "Fon" },
            new() { Symbol = "ZZZ", Name = "Bitcoin", Category = "Kripto" }
        };

        var results = AssetSearch.Find(catalog, "bitcoin", 10);

        Assert.Equal("ZZZ", results[0].Symbol);
        Assert.Equal("AAA", results[1].Symbol);
    }

    [Fact]
    public void Find_KategoriUzerindenDeEslesir()
    {
        var results = AssetSearch.Find(Catalog, "kripto", 10);
        Assert.Equal("BTC-USD", Assert.Single(results).Symbol);
    }

    [Fact]
    public void Find_BosAramaKatalogSirasiniKorur()
    {
        var results = AssetSearch.Find(Catalog, "", 3);

        Assert.Equal(3, results.Count);
        Assert.Equal(Catalog.Take(3).Select(x => x.Symbol), results.Select(x => x.Symbol));
    }

    [Fact]
    public void Find_LimitiAsmaz()
    {
        var results = AssetSearch.Find(Catalog, "is", 2);
        Assert.Equal(2, results.Count);
    }

    [Fact]
    public void Find_EslesmeYoksaBosDoner()
    {
        Assert.Empty(AssetSearch.Find(Catalog, "boyle-bir-sey-yok", 10));
    }

    [Fact]
    public void Matches_BosAramaHerSeyiKabulEder()
    {
        Assert.True(AssetSearch.Matches("Şişecam", string.Empty));
    }

    [Fact]
    public void Matches_NormalizeEdilmisAramaylaCalisir()
    {
        Assert.True(AssetSearch.Matches("Şişecam", AssetSearch.Normalize("sisecam")));
        Assert.False(AssetSearch.Matches("Şişecam", AssetSearch.Normalize("aselsan")));
    }
}
