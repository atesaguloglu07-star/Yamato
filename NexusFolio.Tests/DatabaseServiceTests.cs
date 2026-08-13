using System;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for the database layer. What is really at stake here is data loss and
/// privacy: the database must open in the right place, data from an older install
/// must not disappear, and everything written must read back unchanged.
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
    public void InitializeDatabase_CreatesTheFileAtTheGivenPath()
    {
        using var workspace = new TempWorkspace();
        var expected = Path.Combine(workspace.Root, "portfolio.db");

        var service = NewService(workspace);

        Assert.Equal(expected, service.DatabasePath);
        Assert.True(File.Exists(expected));
    }

    [Fact]
    public void Constructor_CreatesTheFolderWhenMissing()
    {
        using var workspace = new TempWorkspace();
        var nested = Path.Combine(workspace.Root, "not", "yet", "portfolio.db");

        var service = new DatabaseService(nested);
        service.InitializeDatabase();

        Assert.True(File.Exists(nested));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_RejectsAnEmptyPath(string path)
    {
        Assert.Throws<ArgumentException>(() => new DatabaseService(path));
    }

    [Fact]
    public void Constructor_SurvivesAFolderNameContainingASemicolon()
    {
        // Had the connection string been concatenated by hand, this folder name
        // would have split it in two.
        using var workspace = new TempWorkspace();
        var awkward = Path.Combine(workspace.Root, "My;Portfolio", "portfolio.db");

        var service = new DatabaseService(awkward);
        service.InitializeDatabase();
        service.AddPortfolioItem(NewItem("THYAO.IS"));

        Assert.Single(service.GetPortfolio());
        Assert.True(File.Exists(awkward));
    }

    [Fact]
    public void InitializeDatabase_CanBeCalledTwice()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(NewItem("ASELS.IS"));

        service.InitializeDatabase();

        // Tables must not be recreated: existing data has to stay put.
        Assert.Single(service.GetPortfolio());
    }

    [Fact]
    public void AddPortfolioItem_ReadsBackEveryField()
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
    public void AddPortfolioItem_PreservesFractionalQuantities()
    {
        // 0.0025 BTC has to be enterable: quantity is not an integer.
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
    public void AddPortfolioItem_PreservesEightDecimalPrecision()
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
    public void AddPortfolioItem_PreservesFractionalFundUnits()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddPortfolioItem(new PortfolioItem
        {
            Symbol = "AFA.IS",
            CompanyName = "Ak Portfolio Fund",
            Quantity = 1.234567m,
            AveragePrice = 12.5m
        });

        Assert.Equal(1.234567m, Assert.Single(service.GetPortfolio()).Quantity);
    }

    [Fact]
    public void ALegacyIntegerColumnStillStoresFractionalQuantities()
    {
        // In older databases the column was declared INTEGER. SQLite is dynamically
        // typed: a value that cannot be represented exactly as an integer is stored
        // as REAL, so the table does not need rebuilding. This test proves it.
        using var workspace = new TempWorkspace();
        var path = Path.Combine(workspace.Root, "legacy.db");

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
    public void TotalCost_IsQuantityTimesPrice()
    {
        var item = new PortfolioItem { Quantity = 0.0025m, AveragePrice = 96000m };
        Assert.Equal(240m, item.TotalCost);
    }

    [Fact]
    public void ProfitLoss_IsCorrectWithAFractionalQuantity()
    {
        var item = new PortfolioItem
        {
            Quantity = 0.5m,
            AveragePrice = 100m,
            CurrentPrice = 120m
        };

        Assert.Equal(10m, item.ProfitLoss);          // (120 - 100) * 0.5
        Assert.Equal(20m, item.ProfitLossPercentage);
    }

    [Fact]
    public void DeletePortfolioItem_RemovesOnlyTheTarget()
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
    public void Portfolio_AcceptsTheSameSymbolMoreThanOnce()
    {
        // The same stock bought on different dates stays as separate rows: the app
        // is a notebook, and every purchase is its own entry.
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddPortfolioItem(NewItem("THYAO.IS"));
        service.AddPortfolioItem(NewItem("THYAO.IS"));

        Assert.Equal(2, service.GetPortfolio().Count);
    }

    [Fact]
    public void Favorites_AreAddedReadAndRemoved()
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
    public void AddFavorite_DoesNotThrowOnADuplicate()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddFavorite("BTC-USD");
        service.AddFavorite("BTC-USD");

        Assert.Single(service.GetFavorites());
    }

    [Fact]
    public void Alarms_AreAddedTriggeredAndRemoved()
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
    public void DataIsVisibleFromANewInstanceOnTheSamePath()
    {
        // Confirms the data survives closing and reopening the app.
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
    public void InitializeDatabase_AddsMissingColumnsToAnOlderDatabase()
    {
        // Older versions had no PurchaseDate or DividendIncome column. After an
        // upgrade the old database still has to be readable.
        using var workspace = new TempWorkspace();
        var path = Path.Combine(workspace.Root, "legacy.db");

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
    public void MigrateLegacyDatabase_CopiesTheOldDatabaseToTheNewLocation()
    {
        using var workspace = new TempWorkspace();
        var legacyDirectory = Path.Combine(workspace.Root, "old-install");
        Directory.CreateDirectory(legacyDirectory);
        var legacy = Path.Combine(legacyDirectory, "Test.db");

        var source = new DatabaseService(legacy);
        source.InitializeDatabase();
        source.AddPortfolioItem(NewItem("SISE.IS"));

        var target = Path.Combine(workspace.Root, "new", "portfolio.db");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        DatabaseService.MigrateLegacyDatabase(target, legacyDirectory);

        Assert.True(File.Exists(target));
        Assert.Equal("SISE.IS", Assert.Single(new DatabaseService(target).GetPortfolio()).Symbol);
        Assert.True(File.Exists(legacy)); // copied, not moved
    }

    [Fact]
    public void MigrateLegacyDatabase_SearchesParentFoldersToo()
    {
        // The app runs out of bin\Debug\net9.0-windows while the old database sits
        // in the project root, so the search has to climb upward.
        using var workspace = new TempWorkspace();
        var legacy = Path.Combine(workspace.Root, "Test.db");

        var source = new DatabaseService(legacy);
        source.InitializeDatabase();
        source.AddPortfolioItem(NewItem("EREGL.IS"));

        var deep = Path.Combine(workspace.Root, "bin", "Debug", "net9.0-windows");
        Directory.CreateDirectory(deep);

        var target = Path.Combine(workspace.Root, "new", "portfolio.db");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        DatabaseService.MigrateLegacyDatabase(target, deep);

        Assert.Equal("EREGL.IS", Assert.Single(new DatabaseService(target).GetPortfolio()).Symbol);
    }

    [Fact]
    public void MigrateLegacyDatabase_PassesQuietlyWhenThereIsNothingToMigrate()
    {
        using var workspace = new TempWorkspace();
        var target = Path.Combine(workspace.Root, "portfolio.db");

        DatabaseService.MigrateLegacyDatabase(target, workspace.Root);

        Assert.False(File.Exists(target));

        // With nothing to migrate the app still has to open on an empty database.
        var service = new DatabaseService(target);
        service.InitializeDatabase();
        Assert.Empty(service.GetPortfolio());
    }

    [Fact]
    public void MigrateLegacyDatabase_DoesNotOverwriteAnExistingDatabase()
    {
        using var workspace = new TempWorkspace();
        var legacy = Path.Combine(workspace.Root, "Test.db");
        var legacyService = new DatabaseService(legacy);
        legacyService.InitializeDatabase();
        legacyService.AddPortfolioItem(NewItem("OLD.IS"));

        var target = Path.Combine(workspace.Root, "new", "portfolio.db");
        var current = new DatabaseService(target);
        current.InitializeDatabase();
        current.AddPortfolioItem(NewItem("CURRENT.IS"));

        DatabaseService.MigrateLegacyDatabase(target, workspace.Root);

        // Current data must survive; the old file must not be written over it.
        Assert.Equal("CURRENT.IS", Assert.Single(new DatabaseService(target).GetPortfolio()).Symbol);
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
