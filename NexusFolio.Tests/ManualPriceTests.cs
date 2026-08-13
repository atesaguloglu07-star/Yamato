using System;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for hand-priced positions.
///
/// These exist for assets no data source carries — Turkish mutual funds (TEFAS)
/// are not on Yahoo, and TEFAS blocks automated access. The user supplies the
/// price instead. Two things must hold: the value survives a round trip, and the
/// row is never sent to the price service (a fund code like TTE would otherwise
/// match TotalEnergies and show a real price for the wrong instrument).
/// </summary>
public class ManualPriceTests
{
    private static DatabaseService NewService(TempWorkspace workspace)
    {
        var service = new DatabaseService(Path.Combine(workspace.Root, "portfolio.db"));
        service.InitializeDatabase();
        return service;
    }

    private static PortfolioItem ManualItem(string symbol, decimal price) => new()
    {
        Symbol = symbol,
        CompanyName = symbol,
        Quantity = 100m,
        AveragePrice = 10m,
        PurchaseDate = new DateTime(2025, 1, 1),
        IsManualPrice = true,
        ManualPrice = price
    };

    [Fact]
    public void ManualPriceSurvivesARoundTrip()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddPortfolioItem(ManualItem("AFA", 12.3456m));

        var item = Assert.Single(service.GetPortfolio());
        Assert.True(item.IsManualPrice);
        Assert.Equal(12.3456m, item.ManualPrice);
    }

    [Fact]
    public void NormalPositionsDefaultToLivePricing()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddPortfolioItem(new PortfolioItem
        {
            Symbol = "AAPL",
            CompanyName = "Apple",
            Quantity = 5m,
            AveragePrice = 200m
        });

        var item = Assert.Single(service.GetPortfolio());
        Assert.False(item.IsManualPrice);
        Assert.Equal(0m, item.ManualPrice);
    }

    [Fact]
    public void UpdateManualPrice_ChangesOnlyTheTarget()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(ManualItem("AFA", 10m));
        service.AddPortfolioItem(ManualItem("YAY", 20m));

        var target = service.GetPortfolio().First(x => x.Symbol == "AFA");
        service.UpdateManualPrice(target.Id, 15.5m);

        var portfolio = service.GetPortfolio();
        Assert.Equal(15.5m, portfolio.Single(x => x.Symbol == "AFA").ManualPrice);
        Assert.Equal(20m, portfolio.Single(x => x.Symbol == "YAY").ManualPrice);
    }

    [Fact]
    public void UpdateManualPrice_MarksTheRowAsManual()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(new PortfolioItem
        {
            Symbol = "AFA",
            CompanyName = "A fund",
            Quantity = 1m,
            AveragePrice = 1m
        });

        var item = Assert.Single(service.GetPortfolio());
        Assert.False(item.IsManualPrice);

        service.UpdateManualPrice(item.Id, 7m);

        var updated = Assert.Single(service.GetPortfolio());
        Assert.True(updated.IsManualPrice);
        Assert.Equal(7m, updated.ManualPrice);
    }

    [Fact]
    public void AnOlderDatabaseGetsTheNewColumnsWithSafeDefaults()
    {
        // Upgrading must not turn existing live positions into hand-priced ones.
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
                    Quantity DECIMAL NOT NULL,
                    AveragePrice DECIMAL NOT NULL
                );
                INSERT INTO Portfolio (Symbol, CompanyName, Quantity, AveragePrice)
                VALUES ('AAPL', 'Apple', 5, 200);";
            command.ExecuteNonQuery();
        }

        var service = new DatabaseService(path);
        service.InitializeDatabase();

        var item = Assert.Single(service.GetPortfolio());
        Assert.Equal("AAPL", item.Symbol);
        Assert.False(item.IsManualPrice);
        Assert.Equal(0m, item.ManualPrice);
    }

    [Fact]
    public void ProfitLossWorksFromAHandEnteredPrice()
    {
        var item = new PortfolioItem
        {
            Quantity = 100m,
            AveragePrice = 10m,
            IsManualPrice = true,
            ManualPrice = 12m
        };

        // The refresh loop copies ManualPrice into CurrentPrice for these rows.
        item.CurrentPrice = item.ManualPrice;

        Assert.Equal(200m, item.ProfitLoss);
        Assert.Equal(20m, item.ProfitLossPercentage);
    }

    [Fact]
    public void ManualRowsAreLabelledSoTheyAreNotReadAsLive()
    {
        Assert.Equal("manual", new PortfolioItem { IsManualPrice = true }.PriceSourceLabel);
        Assert.Equal(string.Empty, new PortfolioItem { IsManualPrice = false }.PriceSourceLabel);
    }

    [Fact]
    public void ManualRowsHaveNoDailyChange()
    {
        // PreviousClose stays 0 for these, so the 24h column shows "-" instead of
        // implying a movement nobody measured.
        var item = new PortfolioItem
        {
            IsManualPrice = true,
            ManualPrice = 12m,
            CurrentPrice = 12m,
            PreviousClose = 0m
        };

        Assert.Equal(0m, item.DailyChangePercentage);
        Assert.Equal("-", item.DailyChangeFormatted);
    }
}
