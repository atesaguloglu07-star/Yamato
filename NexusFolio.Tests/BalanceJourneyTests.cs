using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for "I started with X and I have Y — how much of that did I earn?"
///
/// The obvious answer, Y minus X, is wrong the moment any money is paid in: adding
/// $500 raises the balance by $500 without a single holding having moved. For a
/// portfolio being paid into regularly that is not a rounding error, it is most of
/// the number. Everything here exists to keep the two apart.
/// </summary>
public class BalanceJourneyTests
{
    private static PortfolioItem Lot(decimal cost, decimal current, int daysAgo) => new()
    {
        Symbol = "BTC-USD",
        CompanyName = "Bitcoin",
        Quantity = 1m,
        AveragePrice = cost,
        CurrentPrice = current,
        PurchaseDate = DateTime.Now.Date.AddDays(-daysAgo)
    };

    /// <summary>Builds the journey the way the app does: from the ledger and today's value.</summary>
    private static BalanceJourney Build(IReadOnlyList<PortfolioItem> positions, IReadOnlyList<SaleItem>? sales = null)
    {
        var closed = sales ?? Array.Empty<SaleItem>();

        var value = positions.Where(p => p.HasPrice).Sum(p => p.CurrentValue)
                    + closed.Sum(s => s.Proceeds);

        return BalanceJourney.Build(CashFlowLedger.Build(positions.ToList(), closed.ToList()), value);
    }

    [Fact]
    public void WithNoFurtherPaymentsTheProfitIsSimplyTheDifference()
    {
        var journey = Build(new[] { Lot(cost: 1000m, current: 1600m, daysAgo: 60) });

        Assert.Equal(1000m, journey.StartedWith);
        Assert.Equal(0m, journey.AddedSince);
        Assert.Equal(1600m, journey.Now);
        Assert.Equal(600m, journey.ProfitLoss);
        Assert.Equal(60m, journey.Percentage);
    }

    [Fact]
    public void MoneyAddedLaterIsNotCountedAsProfit()
    {
        // The whole point. Opened with 1,000, added 500, now holding 1,700.
        // The naive reading is +700; only 200 of it was earned.
        var journey = Build(new[]
        {
            Lot(cost: 1000m, current: 1100m, daysAgo: 60),
            Lot(cost: 500m, current: 600m, daysAgo: 10)
        });

        Assert.Equal(1000m, journey.StartedWith);
        Assert.Equal(500m, journey.AddedSince);
        Assert.Equal(1700m, journey.Now);
        Assert.Equal(200m, journey.ProfitLoss);
    }

    [Fact]
    public void AddingMoneyOnItsOwnChangesNothingAboutTheProfit()
    {
        // Paying money in and immediately looking at the screen must not move the
        // profit figure by a penny in either direction.
        var before = Build(new[] { Lot(cost: 1000m, current: 1200m, daysAgo: 60) });

        var after = Build(new[]
        {
            Lot(cost: 1000m, current: 1200m, daysAgo: 60),
            Lot(cost: 500m, current: 500m, daysAgo: 0)   // just bought, no movement yet
        });

        Assert.Equal(before.ProfitLoss, after.ProfitLoss);
        Assert.Equal(1700m, after.Now);       // the balance did jump
        Assert.Equal(200m, after.ProfitLoss); // the profit did not
    }

    [Fact]
    public void ThePercentageIsMeasuredAgainstEverythingPutIn()
    {
        // Not against the opening balance alone: money added is capital at risk too,
        // and measuring 200 of profit against the first 1,000 would report 20% on a
        // portfolio that has 1,500 in it.
        var journey = Build(new[]
        {
            Lot(cost: 1000m, current: 1100m, daysAgo: 60),
            Lot(cost: 500m, current: 600m, daysAgo: 10)
        });

        Assert.Equal(1500m, journey.Baseline);
        Assert.Equal(200m / 1500m * 100m, journey.Percentage);
    }

    [Fact]
    public void SeveralPurchasesOnTheOpeningDayAreOnePayment()
    {
        // Three orders on the day the portfolio was opened is one act of funding it,
        // and splitting them would misreport what it started with.
        var journey = Build(new[]
        {
            Lot(cost: 400m, current: 400m, daysAgo: 30),
            Lot(cost: 300m, current: 300m, daysAgo: 30),
            Lot(cost: 300m, current: 300m, daysAgo: 30)
        });

        Assert.Equal(1000m, journey.StartedWith);
        Assert.Equal(0m, journey.AddedSince);
        Assert.Equal(0, journey.TopUpCount);
    }

    [Fact]
    public void TheOpeningDayIsTheEarliestPurchaseNotTheFirstRowEntered()
    {
        // Recording an older transaction after a newer one is normal, and it moves
        // where the story starts.
        var journey = Build(new[]
        {
            Lot(cost: 500m, current: 500m, daysAgo: 10),
            Lot(cost: 200m, current: 200m, daysAgo: 90)
        });

        Assert.Equal(200m, journey.StartedWith);
        Assert.Equal(500m, journey.AddedSince);
        Assert.Equal(DateOnly.FromDateTime(DateTime.Now.Date.AddDays(-90)), journey.StartedOn);
    }

    [Fact]
    public void ALossIsReportedAsOne()
    {
        var journey = Build(new[] { Lot(cost: 1000m, current: 800m, daysAgo: 60) });

        Assert.False(journey.IsUp);
        Assert.Equal(-200m, journey.ProfitLoss);
        Assert.Equal("-$ 200.00", journey.ProfitLossFormatted);
        Assert.Equal("▼", journey.Arrow);
    }

    [Fact]
    public void SellingDoesNotLookLikeALoss()
    {
        // Selling turns an asset into cash; the cash stays counted, so the balance
        // does not fall and nothing has to be added back.
        var sale = new SaleItem
        {
            Symbol = "BTC-USD",
            Quantity = 1m,
            BuyPrice = 1000m,
            SellPrice = 1200m,
            PurchaseDate = DateTime.Now.Date.AddDays(-60),
            SaleDate = DateTime.Now.Date.AddDays(-5)
        };

        var journey = Build(Array.Empty<PortfolioItem>(), new[] { sale });

        Assert.Equal(1000m, journey.StartedWith);
        Assert.Equal(1200m, journey.Now);
        Assert.Equal(200m, journey.ProfitLoss);
    }

    [Fact]
    public void TheCommissionIsPartOfWhatWasPutIn()
    {
        var lot = Lot(cost: 1000m, current: 1100m, daysAgo: 60);
        lot.Fee = 5m;

        var journey = Build(new[] { lot });

        Assert.Equal(1005m, journey.StartedWith);
        Assert.Equal(95m, journey.ProfitLoss);
    }

    [Fact]
    public void TheVerdictExplainsWhyTheProfitIsSmallerThanTheBalanceGrew()
    {
        // A reader who cannot see the subtraction will assume the figure is wrong.
        var journey = Build(new[]
        {
            Lot(cost: 1000m, current: 1100m, daysAgo: 60),
            Lot(cost: 500m, current: 600m, daysAgo: 10)
        });

        Assert.Contains("started with $ 1,000.00", journey.Verdict);
        Assert.Contains("$ 1,700.00 today", journey.Verdict);
        Assert.Contains("$ 500.00 of that is money you added", journey.Verdict);
        Assert.Contains("made $ 200.00", journey.Verdict);
    }

    [Fact]
    public void WithNoTopUpsTheVerdictDoesNotMentionThemAtAll()
    {
        var journey = Build(new[] { Lot(cost: 1000m, current: 1600m, daysAgo: 60) });

        Assert.DoesNotContain("added", journey.Verdict);
        Assert.Contains("made $ 600.00", journey.Verdict);
    }

    [Fact]
    public void AnEmptyPortfolioHasNothingToReport()
    {
        var journey = Build(Array.Empty<PortfolioItem>());

        Assert.False(journey.HasData);
        Assert.Equal(string.Empty, journey.Verdict);
        Assert.Equal(0m, journey.Percentage);
    }

    [Fact]
    public void AnUnpricedHoldingDoesNotDragTheBalanceDown()
    {
        // Its cost is still money that went in, but it has no value to count — so
        // counting the cost without the value would report it as a total loss.
        var journey = Build(new[]
        {
            Lot(cost: 1000m, current: 1100m, daysAgo: 60),
            Lot(cost: 200m, current: 0m, daysAgo: 10)      // no price
        });

        // The balance shows what can actually be valued.
        Assert.Equal(1100m, journey.Now);

        // And the unpriced cost is visible in the baseline rather than vanishing,
        // which is what keeps the two figures reconcilable.
        Assert.Equal(1200m, journey.Baseline);
    }
}
