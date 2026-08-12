using System.IO;
using System.Linq;
using BorsaTakipUI.Services;
using Xunit;

namespace BorsaTakipUI.Tests;

/// <summary>
/// Katalog yükleme testleri. Katalog bozuksa uygulama boş açılmamalı,
/// kısa listeye düşüp kullanıcıyı uyarmalı.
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
    public void GecerliKatalogOkunur()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [
              { "symbol": "THYAO.IS", "name": "Türk Hava Yolları", "category": "BİST" },
              { "symbol": "BTC-USD", "name": "Bitcoin", "category": "Kripto" }
            ]
            """);

        var service = new AssetCatalogService(path);

        Assert.Null(service.LoadWarning);
        Assert.Equal(2, service.Definitions.Count);
        Assert.Equal("Türk Hava Yolları", service.Definitions[0].Name);
    }

    [Fact]
    public void SembollerBuyukHarfeCevrilirVeKirpilir()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [ { "symbol": "  thyao.is  ", "name": "THY", "category": "BİST" } ]
            """);

        var service = new AssetCatalogService(path);

        Assert.Equal("THYAO.IS", Assert.Single(service.Definitions).Symbol);
    }

    [Fact]
    public void TekrarEdenSembollerTekleştirilir()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [
              { "symbol": "BTC-USD", "name": "Bitcoin", "category": "Kripto" },
              { "symbol": "btc-usd", "name": "Bitcoin Kopya", "category": "Kripto" }
            ]
            """);

        var service = new AssetCatalogService(path);

        var definition = Assert.Single(service.Definitions);
        Assert.Equal("Bitcoin", definition.Name); // ilk kayıt kazanır
    }

    [Fact]
    public void SembolsuzKayitlarAtilir()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [
              { "symbol": "", "name": "Sembolsüz", "category": "BİST" },
              { "symbol": "AAPL", "name": "Apple", "category": "ABD Hisseleri" }
            ]
            """);

        var service = new AssetCatalogService(path);

        Assert.Equal("AAPL", Assert.Single(service.Definitions).Symbol);
    }

    [Fact]
    public void EksikIsimVeKategoriDoldurulur()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """[ { "symbol": "XU100.IS" } ]""");

        var definition = Assert.Single(new AssetCatalogService(path).Definitions);

        Assert.Equal("XU100.IS", definition.Name);
        Assert.Equal("Diğer", definition.Category);
    }

    [Fact]
    public void DosyaYoksaKisaListeyeDuserVeUyarir()
    {
        var service = new AssetCatalogService(catalogPath: null);

        Assert.NotNull(service.LoadWarning);
        Assert.NotEmpty(service.Definitions);
    }

    [Fact]
    public void BozukJsonKisaListeyeDuserVeUyarir()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, "{ bu gecerli json degil ");

        var service = new AssetCatalogService(path);

        Assert.NotNull(service.LoadWarning);
        Assert.NotEmpty(service.Definitions);
    }

    [Fact]
    public void BosKatalogKisaListeyeDuserVeUyarir()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, "[]");

        var service = new AssetCatalogService(path);

        Assert.NotNull(service.LoadWarning);
        Assert.NotEmpty(service.Definitions);
    }

    [Fact]
    public void NativeQuote_UsdyeCevrilmeyecekSembolleriAyirir()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [
              { "symbol": "TRY=X", "name": "USD/TRY", "category": "Döviz", "quote": "native" },
              { "symbol": "AAPL", "name": "Apple", "category": "ABD Hisseleri" }
            ]
            """);

        var service = new AssetCatalogService(path);

        Assert.Equal("TRY=X", Assert.Single(service.NativeQuoteSymbols));
    }

    [Fact]
    public void CreateMarketItems_BirimiQuoteTuruneGoreVerir()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [
              { "symbol": "TRY=X", "name": "USD/TRY", "category": "Döviz", "quote": "native" },
              { "symbol": "AAPL", "name": "Apple", "category": "ABD Hisseleri" }
            ]
            """);

        var items = new AssetCatalogService(path).CreateMarketItems();

        Assert.Equal(string.Empty, items.Single(x => x.Symbol == "TRY=X").Unit);
        Assert.Equal("$", items.Single(x => x.Symbol == "AAPL").Unit);
    }

    [Fact]
    public void Categories_TekrarsizVeSirali()
    {
        using var workspace = new TempWorkspace();
        var path = WriteCatalog(workspace, """
            [
              { "symbol": "BTC-USD", "name": "Bitcoin", "category": "Kripto" },
              { "symbol": "ETH-USD", "name": "Ethereum", "category": "Kripto" },
              { "symbol": "AAPL", "name": "Apple", "category": "ABD Hisseleri" }
            ]
            """);

        var categories = new AssetCatalogService(path).Categories.ToList();

        Assert.Equal(new[] { "ABD Hisseleri", "Kripto" }, categories);
    }

    [Fact]
    public void UygulamaKatalogu_GercektenYuklenir()
    {
        // Depodaki Data/assets.json bozulursa bu test kırılır.
        var service = new AssetCatalogService();

        Assert.Null(service.LoadWarning);
        Assert.True(service.Definitions.Count > 100, $"Katalog beklenenden küçük: {service.Definitions.Count}");
        Assert.All(service.Definitions, d => Assert.False(string.IsNullOrWhiteSpace(d.Symbol)));
    }
}
