using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for grouping realized gains into the calendar years a tax return is
/// written in.
///
/// The running total elsewhere in the app spans however long the portfolio has
/// existed, which come March answers nothing. What is needed is one year at a time,
/// split by the kind of asset it came from — and gains kept separate from losses,
/// because a year of +$4,000 against -$3,000 is a different filing from a flat
/// +$1,000 even though both net the same.
/// </summary>
public class TaxYearSummaryTests
{
    private static SaleItem Sale(
        string symbol, decimal quantity, decimal buy, decimal sell, DateTime soldOn,
        decimal buyFee = 0m, decimal sellFee = 0m) => new()
    {
        Symbol = symbol,
        CompanyName = symbol,
        Quantity = quantity,
        BuyPrice = buy,
        SellPrice = sell,
        BuyFee = buyFee,
        SellFee = sellFee,
        PurchaseDate = soldOn.AddDays(-100),
        SaleDate = soldOn
    };

    private static readonly Dictionary<string, string> Categories = new(StringComparer.OrdinalIgnoreCase)
    {
        ["THYAO.IS"] = "Turkish Stocks",
        ["BTC-USD"] = "Crypto",
        ["XAU-GRAM"] = "Commodities"
    };

    private static List<TaxYearSummary> Build(params SaleItem[] sales) =>
        TaxYearSummary.Build(sales, Categories, currentYear: 2026);

    [Fact]
    public void SalesAreGroupedByTheYearTheyWereSoldIn()
    {
        var years = Build(
            Sale("BTC-USD", 1m, 100m, 150m, new DateTime(2025, 6, 1)),
            Sale("BTC-USD", 1m, 100m, 200m, new DateTime(2026, 2, 1)));

        Assert.Equal(2, years.Count);
        Assert.Equal(2026, years[0].Year);   // newest first
        Assert.Equal(50m, years[1].Realized);
        Assert.Equal(100m, years[0].Realized);
    }

    [Fact]
    public void TheSaleDateDecidesTheYearNotThePurchaseDate()
    {
        // Bought in one year, sold in the next: the gain belongs to the year it was
        // realized, which is the whole basis of the grouping.
        var year = Assert.Single(Build(
            Sale("BTC-USD", 1m, 100m, 150m, new DateTime(2026, 1, 5))));

        Assert.Equal(2026, year.Year);
    }

    [Fact]
    public void GainsAndLossesAreReportedSeparatelyAsWellAsNetted()
    {
        var year = Assert.Single(Build(
            Sale("BTC-USD", 1m, 100m, 500m, new DateTime(2026, 3, 1)),    // +400
            Sale("THYAO.IS", 1m, 500m, 200m, new DateTime(2026, 4, 1)))); // −300

        Assert.Equal(400m, year.Gains);
        Assert.Equal(300m, year.Losses);
        Assert.Equal(100m, year.Realized);
        Assert.True(year.HasLosses);
        Assert.Contains("in gains against", year.GrossSummary);
    }

    [Fact]
    public void AYearWithNoLosingTradesSaysSo()
    {
        var year = Assert.Single(Build(Sale("BTC-USD", 1m, 100m, 150m, new DateTime(2026, 3, 1))));

        Assert.False(year.HasLosses);
        Assert.Contains("no losing trades", year.GrossSummary);
    }

    [Fact]
    public void EachYearIsSplitByTheKindOfAssetItCameFrom()
    {
        var year = Assert.Single(Build(
            Sale("BTC-USD", 1m, 100m, 300m, new DateTime(2026, 3, 1)),
            Sale("THYAO.IS", 1m, 100m, 150m, new DateTime(2026, 4, 1)),
            Sale("THYAO.IS", 1m, 100m, 120m, new DateTime(2026, 5, 1))));

        Assert.Equal(2, year.ByCategory.Count);

        var crypto = year.ByCategory.Single(c => c.Category == "Crypto");
        var turkish = year.ByCategory.Single(c => c.Category == "Turkish Stocks");

        Assert.Equal(200m, crypto.Realized);
        Assert.Equal(70m, turkish.Realized);
        Assert.Equal("2 sales", turkish.SaleSummary);
    }

    [Fact]
    public void CategoriesAreOrderedByHowMuchTheyMovedInEitherDirection()
    {
        // A large loss deserves the top of the list as much as a large gain.
        var year = Assert.Single(Build(
            Sale("BTC-USD", 1m, 100m, 110m, new DateTime(2026, 3, 1)),      // +10
            Sale("THYAO.IS", 1m, 500m, 100m, new DateTime(2026, 4, 1))));   // −400

        Assert.Equal("Turkish Stocks", year.ByCategory[0].Category);
    }

    [Fact]
    public void AnUnknownSymbolFallsUnderOtherRatherThanBeingDropped()
    {
        var year = Assert.Single(Build(Sale("MYSTERY", 1m, 100m, 150m, new DateTime(2026, 3, 1))));

        Assert.Equal("Other", Assert.Single(year.ByCategory).Category);
        Assert.Equal(50m, year.Realized);
    }

    [Fact]
    public void CommissionIsCountedOnBothSides()
    {
        var year = Assert.Single(Build(
            Sale("BTC-USD", 10m, 10m, 20m, new DateTime(2026, 3, 1), buyFee: 2m, sellFee: 3m)));

        Assert.Equal(102m, year.CostBasis);    // 100 + 2
        Assert.Equal(197m, year.Proceeds);     // 200 − 3
        Assert.Equal(95m, year.Realized);
        Assert.Equal(5m, year.Fees);
    }

    [Fact]
    public void TheCurrentYearIsMarkedAsIncomplete()
    {
        // "2026" beside a figure that still has nine months to run reads as final.
        var years = Build(
            Sale("BTC-USD", 1m, 100m, 150m, new DateTime(2026, 3, 1)),
            Sale("BTC-USD", 1m, 100m, 150m, new DateTime(2025, 3, 1)));

        Assert.Equal("2026 (so far)", years[0].YearLabel);
        Assert.Equal("2025", years[1].YearLabel);
    }

    [Fact]
    public void YearsWithNoSalesAreLeftOutEntirely()
    {
        // An empty year is not a fact about the portfolio, and padding the list with
        // them buries the years that need attention.
        var years = Build(
            Sale("BTC-USD", 1m, 100m, 150m, new DateTime(2024, 3, 1)),
            Sale("BTC-USD", 1m, 100m, 150m, new DateTime(2026, 3, 1)));

        Assert.Equal(new[] { 2026, 2024 }, years.Select(y => y.Year));
    }

    [Fact]
    public void NothingSoldProducesNoYears()
    {
        Assert.Empty(Build());
    }
}
