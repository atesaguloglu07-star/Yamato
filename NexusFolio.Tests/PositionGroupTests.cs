using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for combining several purchases of one asset.
///
/// Buying gold twice writes two rows, each with its own date and price. That detail
/// is worth keeping, but on its own it never answers "how much do I hold, and what
/// did it cost me on average" — which is what these calculations are for.
/// </summary>
public class PositionGroupTests
{
    private static PortfolioItem Lot(decimal quantity, decimal cost, decimal current, int daysAgo = 30) => new()
    {
        Symbol = "XAU-GRAM",
        CompanyName = "Gold (gram)",
        Quantity = quantity,
        AveragePrice = cost,
        CurrentPrice = current,
        PurchaseDate = DateTime.Now.AddDays(-daysAgo)
    };

    [Fact]
    public void TotalsAddUpAcrossPurchases()
    {
        var group = new PositionGroup("XAU-GRAM");
        group.Refresh(new[] { Lot(0.10m, 143.85m, 140m), Lot(0.25m, 135.75m, 140m) });

        Assert.Equal(0.35m, group.TotalQuantity);
        Assert.Equal(48.3225m, group.TotalCost);   // 14.385 + 33.9375
        Assert.Equal(49m, group.CurrentValue);     // 0.35 * 140
        Assert.Equal(2, group.LotCount);
    }

    [Fact]
    public void AverageCostIsWeightedByQuantityNotAPlainAverage()
    {
        // The plain average of 143.85 and 135.75 is 139.80, which is wrong: far more
        // was bought at the lower price.
        var group = new PositionGroup("XAU-GRAM");
        group.Refresh(new[] { Lot(0.10m, 143.85m, 140m), Lot(0.25m, 135.75m, 140m) });

        Assert.Equal(138.064285714285714285714286m, Math.Round(group.AverageCost, 24));
        Assert.NotEqual(139.80m, Math.Round(group.AverageCost, 2));
        Assert.Equal(138.06m, Math.Round(group.AverageCost, 2));
    }

    [Fact]
    public void ProfitIsTheSumOfWhatEachPurchaseIsWorth()
    {
        var group = new PositionGroup("XAU-GRAM");
        group.Refresh(new[] { Lot(0.10m, 143.85m, 140m), Lot(0.25m, 135.75m, 140m) });

        // 49.00 value against 48.3225 cost
        Assert.Equal(0.6775m, group.ProfitLoss);
        Assert.True(group.ProfitLossPercentage > 0);
    }

    [Fact]
    public void DividendsCountTowardsTheGroupProfit()
    {
        var withDividend = Lot(10m, 10m, 10m);
        withDividend.DividendIncome = 5m;

        var group = new PositionGroup("X");
        group.Refresh(new[] { withDividend });

        // Price went nowhere, but the dividend is still money earned.
        Assert.Equal(5m, group.ProfitLoss);
    }

    [Fact]
    public void HoldingPeriodComesFromTheEarliestPurchase()
    {
        var group = new PositionGroup("XAU-GRAM");
        group.Refresh(new[] { Lot(1m, 100m, 110m, daysAgo: 10), Lot(1m, 100m, 110m, daysAgo: 90) });

        Assert.Equal(90, group.HoldingDays);
    }

    [Fact]
    public void AnnualizedReturnScalesToAYear()
    {
        // 10% over 73 days is 50% a year (365 / 73 = 5).
        var group = new PositionGroup("X");
        group.Refresh(new[] { Lot(1m, 100m, 110m, daysAgo: 73) });

        Assert.NotNull(group.AnnualizedReturn);
        Assert.Equal(50m, Math.Round(group.AnnualizedReturn!.Value, 2));
    }

    [Fact]
    public void AnnualizedReturnIsWithheldForVeryNewPositions()
    {
        // Two days of movement annualises to a spectacular number that means nothing.
        var group = new PositionGroup("X");
        group.Refresh(new[] { Lot(1m, 100m, 110m, daysAgo: 2) });

        Assert.Null(group.AnnualizedReturn);
        Assert.DoesNotContain("/yr", group.HoldingSummary);
    }

    [Fact]
    public void AnEmptyGroupDoesNotDivideByZero()
    {
        var group = new PositionGroup("X");
        group.Refresh(Array.Empty<PortfolioItem>());

        Assert.Equal(0m, group.AverageCost);
        Assert.Equal(0m, group.ProfitLossPercentage);
        Assert.Null(group.AnnualizedReturn);
    }

    [Fact]
    public void TheSummaryTextCountsPurchases()
    {
        var group = new PositionGroup("X");

        group.Refresh(new[] { Lot(1m, 100m, 100m) });
        Assert.Equal("1 purchase", group.LotSummary);

        group.Refresh(new[] { Lot(1m, 100m, 100m), Lot(1m, 100m, 100m) });
        Assert.Equal("2 purchases", group.LotSummary);
    }

    // --- Per-lot detail ----------------------------------------------------

    [Fact]
    public void EachPurchaseReportsItsOwnHoldingPeriod()
    {
        var recent = Lot(1m, 100m, 110m, daysAgo: 0);
        var older = Lot(1m, 100m, 110m, daysAgo: 1);

        Assert.Equal("today", recent.HoldingLabel);
        Assert.Equal("1 day", older.HoldingLabel);
    }

    [Fact]
    public void APurchaseTooNewToAnnualiseSaysSo()
    {
        Assert.Equal("—", Lot(1m, 100m, 110m, daysAgo: 3).AnnualizedLabel);
        Assert.Contains("/yr", Lot(1m, 100m, 110m, daysAgo: 73).AnnualizedLabel);
    }

    // --- Category breakdown ------------------------------------------------

    private static PortfolioItem At(string symbol, decimal quantity, decimal cost, decimal current) => new()
    {
        Symbol = symbol,
        Quantity = quantity,
        AveragePrice = cost,
        CurrentPrice = current
    };

    [Fact]
    public void CategoriesSplitTheProfitByWhereItCameFrom()
    {
        var positions = new[]
        {
            At("BTC-USD", 1m, 100m, 150m),      // Crypto: +50
            At("XAU-GRAM", 1m, 100m, 90m),      // Commodities: -10
        };
        var map = new Dictionary<string, string>
        {
            ["BTC-USD"] = "Crypto",
            ["XAU-GRAM"] = "Commodities"
        };

        var rows = CategoryPerformance.Build(positions, map);

        Assert.Equal(50m, rows.Single(r => r.Category == "Crypto").ProfitLoss);
        Assert.Equal(-10m, rows.Single(r => r.Category == "Commodities").ProfitLoss);
    }

    [Fact]
    public void CategorySharesAddUpToTheWholePortfolio()
    {
        var positions = new[] { At("A", 1m, 50m, 75m), At("B", 1m, 50m, 25m) };
        var map = new Dictionary<string, string> { ["A"] = "Crypto", ["B"] = "ETF" };

        var rows = CategoryPerformance.Build(positions, map);

        Assert.Equal(100, rows.Sum(r => r.Share), 1);
        Assert.Equal(75, rows.Single(r => r.Category == "Crypto").Share, 1);
    }

    [Fact]
    public void AnUnknownSymbolIsNotDroppedFromTheBreakdown()
    {
        // The parts have to add up to the whole, even for a hand-typed symbol.
        var positions = new[] { At("MYSTERY", 1m, 40m, 60m) };

        var row = Assert.Single(CategoryPerformance.Build(positions, new Dictionary<string, string>()));

        Assert.Equal("Other", row.Category);
        Assert.Equal(20m, row.ProfitLoss);
    }

    [Fact]
    public void CategoriesAreOrderedByHowMuchIsInThem()
    {
        var positions = new[] { At("A", 1m, 10m, 10m), At("B", 1m, 90m, 90m) };
        var map = new Dictionary<string, string> { ["A"] = "Small", ["B"] = "Large" };

        var rows = CategoryPerformance.Build(positions, map);

        Assert.Equal("Large", rows[0].Category);
    }
}
