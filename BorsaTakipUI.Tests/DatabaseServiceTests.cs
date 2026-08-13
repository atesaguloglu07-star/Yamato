using System;
using System.IO;
using System.Linq;
using BorsaTakipUI.Models;
using BorsaTakipUI.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace BorsaTakipUI.Tests;

/// <summary>
/// Veritabanı katmanının testleri. Buradaki asıl mesele veri kaybı ve gizlilik:
/// veritabanı doğru yerde açılmalı, eski kurulumdan gelen veri kaybolmamalı ve
/// yazılan her şey geri okunabilmeli.
/// </summary>
public class DatabaseServiceTests
{
    private static DatabaseService NewService(TempWorkspace workspace)
    {
        var service = new DatabaseService(Path.Combine(workspace.Root, "portfolio.db"));
        service.InitializeDatabase();
        return service;
    }

    [Fact]
    public void InitializeDatabase_VerilenYoldaDosyayiOlusturur()
    {
        using var workspace = new TempWorkspace();
        var expected = Path.Combine(workspace.Root, "portfolio.db");

        var service = NewService(workspace);

        Assert.Equal(expected, service.DatabasePath);
        Assert.True(File.Exists(expected));
    }

    [Fact]
    public void Kurucu_KlasorYoksaOlusturur()
    {
        using var workspace = new TempWorkspace();
        var nested = Path.Combine(workspace.Root, "henuz", "olmayan", "portfolio.db");

        var service = new DatabaseService(nested);
        service.InitializeDatabase();

        Assert.True(File.Exists(nested));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Kurucu_BosYolReddeder(string path)
    {
        Assert.Throws<ArgumentException>(() => new DatabaseService(path));
    }

    [Fact]
    public void Kurucu_NoktaliVirgulIcerenKlasorAdiniBozmaz()
    {
        // Bağlantı dizesi elle birleştirilseydi bu klasör adı onu ikiye bölerdi.
        using var workspace = new TempWorkspace();
        var awkward = Path.Combine(workspace.Root, "Yatirim;Portfoy", "portfolio.db");

        var service = new DatabaseService(awkward);
        service.InitializeDatabase();
        service.AddPortfolioItem(NewItem("THYAO.IS"));

        Assert.Single(service.GetPortfolio());
        Assert.True(File.Exists(awkward));
    }

    [Fact]
    public void InitializeDatabase_IkiKezCagrilabilir()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(NewItem("ASELS.IS"));

        service.InitializeDatabase();

        // Tablolar yeniden oluşturulmamalı: mevcut veri yerinde kalmalı.
        Assert.Single(service.GetPortfolio());
    }

    [Fact]
    public void AddPortfolioItem_TumAlanlariGeriOkur()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        var purchased = new DateTime(2025, 3, 14, 10, 30, 0);

        service.AddPortfolioItem(new PortfolioItem
        {
            Symbol = "THYAO.IS",
            CompanyName = "Türk Hava Yolları",
            Quantity = 42,
            AveragePrice = 12.3456m,
            PurchaseDate = purchased,
            DividendIncome = 7.5m
        });

        var item = Assert.Single(service.GetPortfolio());
        Assert.Equal("THYAO.IS", item.Symbol);
        Assert.Equal("Türk Hava Yolları", item.CompanyName);
        Assert.Equal(42, item.Quantity);
        Assert.Equal(12.3456m, item.AveragePrice);
        Assert.Equal(purchased, item.PurchaseDate);
        Assert.Equal(7.5m, item.DividendIncome);
    }

    [Fact]
    public void AddPortfolioItem_KusuratliMiktariKorur()
    {
        // 0,0025 BTC girilebilmeli: miktar tam sayı değil.
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddPortfolioItem(new PortfolioItem
        {
            Symbol = "BTC-USD",
            CompanyName = "Bitcoin",
            Quantity = 0.0025m,
            AveragePrice = 96000m
        });

        Assert.Equal(0.0025m, Assert.Single(service.GetPortfolio()).Quantity);
    }

    [Fact]
    public void AddPortfolioItem_SekizBasamakHassasiyetiKorunur()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddPortfolioItem(new PortfolioItem
        {
            Symbol = "SHIB-USD",
            CompanyName = "Shiba Inu",
            Quantity = 0.00000001m,
            AveragePrice = 0.00001m
        });

        Assert.Equal(0.00000001m, Assert.Single(service.GetPortfolio()).Quantity);
    }

    [Fact]
    public void AddPortfolioItem_FonPayiKusuratiKorunur()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddPortfolioItem(new PortfolioItem
        {
            Symbol = "AFA.IS",
            CompanyName = "Ak Portföy Fonu",
            Quantity = 1.234567m,
            AveragePrice = 12.5m
        });

        Assert.Equal(1.234567m, Assert.Single(service.GetPortfolio()).Quantity);
    }

    [Fact]
    public void EskiIntegerKolonuDaKusuratliMiktariSaklar()
    {
        // Eski veritabanlarında kolon INTEGER olarak tanımlıydı. SQLite dinamik
        // tiplidir: tam sayıya birebir çevrilemeyen değer REAL olarak saklanır,
        // dolayısıyla tabloyu yeniden kurmaya gerek yok. Bu test onu doğrular.
        using var workspace = new TempWorkspace();
        var path = Path.Combine(workspace.Root, "eski.db");

        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = @"
                CREATE TABLE Portfolio (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Symbol TEXT NOT NULL,
                    CompanyName TEXT,
                    Quantity INTEGER NOT NULL,
                    AveragePrice DECIMAL NOT NULL
                );";
            command.ExecuteNonQuery();
        }

        var service = new DatabaseService(path);
        service.InitializeDatabase();
        service.AddPortfolioItem(new PortfolioItem
        {
            Symbol = "BTC-USD",
            CompanyName = "Bitcoin",
            Quantity = 0.0025m,
            AveragePrice = 96000m
        });

        Assert.Equal(0.0025m, Assert.Single(service.GetPortfolio()).Quantity);
    }

    [Fact]
    public void TotalCost_MiktarCarpiFiyat()
    {
        var item = new PortfolioItem { Quantity = 0.0025m, AveragePrice = 96000m };
        Assert.Equal(240m, item.TotalCost);
    }

    [Fact]
    public void ProfitLoss_KusuratliMiktarlaDogruHesaplanir()
    {
        var item = new PortfolioItem
        {
            Quantity = 0.5m,
            AveragePrice = 100m,
            CurrentPrice = 120m
        };

        Assert.Equal(10m, item.ProfitLoss);          // (120 - 100) * 0,5
        Assert.Equal(20m, item.ProfitLossPercentage);
    }

    [Fact]
    public void DeletePortfolioItem_YalnizcaHedefiSiler()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(NewItem("THYAO.IS"));
        service.AddPortfolioItem(NewItem("ASELS.IS"));

        var target = service.GetPortfolio().First(x => x.Symbol == "THYAO.IS");
        service.DeletePortfolioItem(target.Id);

        var remaining = Assert.Single(service.GetPortfolio());
        Assert.Equal("ASELS.IS", remaining.Symbol);
    }

    [Fact]
    public void Portfolio_AyniSembolBirdenCokKezEklenebilir()
    {
        // Farklı tarihlerde alınan aynı hisse ayrı satırlar olarak durmalı:
        // uygulama bir not defteri, her alım ayrı bir kayıt.
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddPortfolioItem(NewItem("THYAO.IS"));
        service.AddPortfolioItem(NewItem("THYAO.IS"));

        Assert.Equal(2, service.GetPortfolio().Count);
    }

    [Fact]
    public void Favorites_EklenirOkunurSilinir()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddFavorite("BTC-USD");
        service.AddFavorite("ETH-USD");
        Assert.Equal(new[] { "BTC-USD", "ETH-USD" }, service.GetFavorites().OrderBy(x => x));

        service.RemoveFavorite("BTC-USD");
        Assert.Equal("ETH-USD", Assert.Single(service.GetFavorites()));
    }

    [Fact]
    public void AddFavorite_AyniSembolIkinciKezHataVermez()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddFavorite("BTC-USD");
        service.AddFavorite("BTC-USD");

        Assert.Single(service.GetFavorites());
    }

    [Fact]
    public void Alarms_EklenirTetiklenirSilinir()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddAlarm(new AlarmItem { Symbol = "BTC-USD", TargetPrice = 95000m });

        var alarm = Assert.Single(service.GetAlarms());
        Assert.Equal("BTC-USD", alarm.Symbol);
        Assert.Equal(95000m, alarm.TargetPrice);
        Assert.False(alarm.IsTriggered);

        service.MarkAlarmTriggered(alarm.Id);
        Assert.True(Assert.Single(service.GetAlarms()).IsTriggered);

        service.DeleteAlarm(alarm.Id);
        Assert.Empty(service.GetAlarms());
    }

    [Fact]
    public void Veri_AyniYolaAcilanYeniOrnektenGorunur()
    {
        // Uygulama kapanıp açıldığında verinin durduğunu doğrular.
        using var workspace = new TempWorkspace();
        var path = Path.Combine(workspace.Root, "portfolio.db");

        var first = new DatabaseService(path);
        first.InitializeDatabase();
        first.AddPortfolioItem(NewItem("KCHOL.IS"));

        var second = new DatabaseService(path);
        second.InitializeDatabase();

        Assert.Equal("KCHOL.IS", Assert.Single(second.GetPortfolio()).Symbol);
    }

    [Fact]
    public void InitializeDatabase_EksikKolonlariEskiVeritabaninaEkler()
    {
        // Eski sürümlerde PurchaseDate ve DividendIncome kolonları yoktu.
        // Güncelleme sonrası eski veritabanı hâlâ okunabilmeli.
        using var workspace = new TempWorkspace();
        var path = Path.Combine(workspace.Root, "eski.db");

        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = @"
                CREATE TABLE Portfolio (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Symbol TEXT NOT NULL,
                    CompanyName TEXT,
                    Quantity INTEGER NOT NULL,
                    AveragePrice DECIMAL NOT NULL
                );
                INSERT INTO Portfolio (Symbol, CompanyName, Quantity, AveragePrice)
                VALUES ('GARAN.IS', 'Garanti BBVA', 10, 5.5);";
            command.ExecuteNonQuery();
        }

        var service = new DatabaseService(path);
        service.InitializeDatabase();

        var item = Assert.Single(service.GetPortfolio());
        Assert.Equal("GARAN.IS", item.Symbol);
        Assert.Equal(10, item.Quantity);
        Assert.Equal(0m, item.DividendIncome);
    }

    [Fact]
    public void MigrateLegacyDatabase_EskiVeritabaniniYeniKonumaKopyalar()
    {
        using var workspace = new TempWorkspace();
        var legacyDirectory = Path.Combine(workspace.Root, "eski-kurulum");
        Directory.CreateDirectory(legacyDirectory);
        var legacy = Path.Combine(legacyDirectory, "Test.db");

        var source = new DatabaseService(legacy);
        source.InitializeDatabase();
        source.AddPortfolioItem(NewItem("SISE.IS"));

        var target = Path.Combine(workspace.Root, "yeni", "portfolio.db");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        DatabaseService.MigrateLegacyDatabase(target, legacyDirectory);

        Assert.True(File.Exists(target));
        Assert.Equal("SISE.IS", Assert.Single(new DatabaseService(target).GetPortfolio()).Symbol);
        Assert.True(File.Exists(legacy)); // kopyalanır, taşınmaz
    }

    [Fact]
    public void MigrateLegacyDatabase_UstKlasorlerdeDeArar()
    {
        // Uygulama bin\Debug\net9.0-windows altından çalışır; eski veritabanı
        // proje kökündedir. Arama yukarı doğru çıkmalı.
        using var workspace = new TempWorkspace();
        var legacy = Path.Combine(workspace.Root, "Test.db");

        var source = new DatabaseService(legacy);
        source.InitializeDatabase();
        source.AddPortfolioItem(NewItem("EREGL.IS"));

        var deep = Path.Combine(workspace.Root, "bin", "Debug", "net9.0-windows");
        Directory.CreateDirectory(deep);

        var target = Path.Combine(workspace.Root, "yeni", "portfolio.db");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        DatabaseService.MigrateLegacyDatabase(target, deep);

        Assert.Equal("EREGL.IS", Assert.Single(new DatabaseService(target).GetPortfolio()).Symbol);
    }

    [Fact]
    public void MigrateLegacyDatabase_EskiVeritabaniYoksaSessizceGecer()
    {
        using var workspace = new TempWorkspace();
        var target = Path.Combine(workspace.Root, "portfolio.db");

        DatabaseService.MigrateLegacyDatabase(target, workspace.Root);

        Assert.False(File.Exists(target));

        // Taşınacak bir şey yoksa uygulama boş bir veritabanıyla açılabilmeli.
        var service = new DatabaseService(target);
        service.InitializeDatabase();
        Assert.Empty(service.GetPortfolio());
    }

    [Fact]
    public void MigrateLegacyDatabase_MevcutVeritabaniniEzmez()
    {
        using var workspace = new TempWorkspace();
        var legacy = Path.Combine(workspace.Root, "Test.db");
        var legacyService = new DatabaseService(legacy);
        legacyService.InitializeDatabase();
        legacyService.AddPortfolioItem(NewItem("ESKI.IS"));

        var target = Path.Combine(workspace.Root, "yeni", "portfolio.db");
        var current = new DatabaseService(target);
        current.InitializeDatabase();
        current.AddPortfolioItem(NewItem("GUNCEL.IS"));

        DatabaseService.MigrateLegacyDatabase(target, workspace.Root);

        // Güncel veri korunmalı; eski dosya üzerine yazmamalı.
        Assert.Equal("GUNCEL.IS", Assert.Single(new DatabaseService(target).GetPortfolio()).Symbol);
    }

    private static PortfolioItem NewItem(string symbol) => new()
    {
        Symbol = symbol,
        CompanyName = symbol,
        Quantity = 1,
        AveragePrice = 1m,
        PurchaseDate = new DateTime(2025, 1, 1)
    };
}
