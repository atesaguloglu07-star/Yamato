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
    public void AnnualizedReturnCompoundsRatherThanScales()
    {
        // Doubled over two years. Compounded that is 41.42% a year, because
        // 1.4142² = 2. Scaling the period return by 365/days — what this used to do —
        // would call it 50%, which is the rate at which money does not double.
        var group = new PositionGroup("X");
        group.Refresh(new[] { Lot(1m, 100m, 200m, daysAgo: 730) });

        Assert.NotNull(group.AnnualizedReturn);
        Assert.Equal(41.42m, Math.Round(group.AnnualizedReturn!.Value, 2));
    }

    [Fact]
    public void AnnualizedReturnIsWithheldUnderThreeMonths()
    {
        // A week was the old floor and it was nowhere near enough: a real holding up
        // 23% in seven days came out as +1,197% a year, printed in the same quiet grey
        // as the figures that mean something.
        var group = new PositionGroup("X");
        group.Refresh(new[] { Lot(1m, 100m, 123m, daysAgo: 7) });

        Assert.Null(group.AnnualizedReturn);

        group.Refresh(new[] { Lot(1m, 100m, 123m, daysAgo: 89) });
        Assert.Null(group.AnnualizedReturn);

        group.Refresh(new[] { Lot(1m, 100m, 123m, daysAgo: 90) });
        Assert.NotNull(group.AnnualizedReturn);
    }

    [Fact]
    public void LosingEverythingAnnualisesToMinusOneHundred()
    {
        // Compounding a growth factor of zero or less has no real answer — a fractional
        // power of a negative number is not a real number at all — and -100% a year is
        // both the truth and the floor: you cannot lose more than all of it.
        Assert.Equal(-100m, PortfolioItem.Annualize(-100m, 200));
        Assert.Equal(-100m, PortfolioItem.Annualize(-140m, 200));
    }

    [Fact]
    public void OverExactlyAYearTheRateIsTheReturnItself()
    {
        // A year is a year: whatever the period return, over 365 days the annual rate
        // is the same number back again.
        Assert.Equal(37m, Math.Round(PortfolioItem.Annualize(37m, 365)!.Value, 6));
        Assert.Equal(-19m, Math.Round(PortfolioItem.Annualize(-19m, 365)!.Value, 6));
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

    // --- What this investment has made -------------------------------------

    [Fact]
    public void ProfitBankedOnThisAssetTravelsWithThePosition()
    {
        // "What has this investment made me" is one question. Answering the open half
        // on the portfolio screen and the banked half in a sales list further down is
        // not an answer to it.
        var group = new PositionGroup("BTC-USD");
        group.Refresh(new[] { Lot(1m, 100m, 140m) }, realizedProfit: 30m, saleCount: 2);

        Assert.Equal(40m, group.ProfitLoss);
        Assert.Equal(30m, group.RealizedProfit);
        Assert.Equal(70m, group.TotalEarned);
        Assert.True(group.HasRealized);
        Assert.Equal("from 2 sales", group.RealizedNote);
    }

    [Fact]
    public void NothingSoldReadsAsADashRatherThanAZero()
    {
        // Zero stated in the same format as a real figure reads as a measurement.
        var group = new PositionGroup("X");
        group.Refresh(new[] { Lot(1m, 100m, 110m) });

        Assert.False(group.HasRealized);
        Assert.Equal("—", group.RealizedDisplay);
        Assert.Equal("—", group.DividendDisplay);
        Assert.Equal("nothing sold yet", group.RealizedNote);
    }

    [Fact]
    public void ThePositionStatesItsShareOfThePortfolio()
    {
        var group = new PositionGroup("X");
        group.Refresh(new[] { Lot(1m, 100m, 250m) }, portfolioValue: 1000m);

        Assert.Equal(25, group.PortfolioShare, 3);
        Assert.Equal("25.0% of portfolio", group.PortfolioShareFormatted);
    }

    [Fact]
    public void AnEmptyPortfolioTotalDoesNotDivideByZero()
    {
        var group = new PositionGroup("X");
        group.Refresh(new[] { Lot(1m, 100m, 250m) });

        Assert.Equal(0, group.PortfolioShare);
        Assert.Equal(string.Empty, group.PortfolioShareFormatted);
    }

    [Fact]
    public void TodaysMoveIsMeasuredAgainstYesterdaysClose()
    {
        var lot = Lot(2m, 100m, 110m);
        lot.PreviousClose = 100m;

        var group = new PositionGroup("X");
        group.Refresh(new[] { lot });

        Assert.True(group.HasDailyChange);
        Assert.Equal(20m, group.DailyChange);       // 2 units × $10
        Assert.Equal(10m, group.DailyChangePercentage);
        Assert.Equal("▲", group.DailyChangeArrow);
    }

    [Fact]
    public void ALotWithNoPreviousCloseDoesNotInflateTodaysMove()
    {
        // Falling back to the current price keeps both sides of the comparison over
        // the same holdings; counting the unmeasured lot as having started at zero
        // would report the whole position as bought today.
        var measured = Lot(1m, 100m, 110m);
        measured.PreviousClose = 100m;
        var unmeasured = Lot(1m, 100m, 110m);

        var group = new PositionGroup("X");
        group.Refresh(new[] { measured, unmeasured });

        Assert.Equal(10m, group.DailyChange);
    }

    [Fact]
    public void APositionNobodyMeasuredReportsNoMoveRatherThanAFlatOne()
    {
        // A hand-priced holding never has a previous close. Falling back to the
        // current price for every lot would make yesterday's value equal today's and
        // produce a confident "today +$ 0.00" — while the lot's own row in the table
        // says "—". The two have to agree.
        var group = new PositionGroup("AFA");
        group.Refresh(new[] { Lot(100m, 2m, 3m) });

        Assert.False(group.HasDailyChange);
        Assert.Equal("—", group.DailyChangeFormatted);
        Assert.Equal(string.Empty, group.DailyChangeArrow);
        Assert.Equal(string.Empty, group.DailyChangePercentageFormatted);
    }

    [Fact]
    public void TheEarningsSentenceSaysWhatWentInAndWhatCameOfIt()
    {
        var group = new PositionGroup("XAU-GRAM");
        group.Refresh(new[] { Lot(1m, 100m, 140m) }, realizedProfit: 25m, saleCount: 1);

        Assert.Contains("You put in $ 100.00", group.EarningsSentence);
        Assert.Contains("worth $ 140.00", group.EarningsSentence);
        Assert.Contains("made $ 40.00", group.EarningsSentence);
        Assert.Contains("$ 25.00 already banked from 1 sale", group.EarningsSentence);
    }

    [Fact]
    public void ALosingPositionSaysLostRatherThanMadeANegativeAmount()
    {
        var group = new PositionGroup("X");
        group.Refresh(new[] { Lot(1m, 100m, 60m) });

        Assert.Contains("lost $ 40.00", group.EarningsSentence);
        Assert.Equal("▼", group.ProfitArrow);
    }

    [Fact]
    public void AnUnpricedPositionSaysWhatWentInAndAdmitsTheRest()
    {
        var group = new PositionGroup("AFA");
        group.Refresh(new[] { Lot(100m, 2m, 0m) });

        // The money spent is known whether or not the asset can be valued today.
        Assert.Equal("$ 200.00", group.InvestedFormatted);
        Assert.Contains("You put in $ 200.00", group.EarningsSentence);
        Assert.Contains("unknown", group.EarningsSentence);
        Assert.True(group.NeedsManualPrice);
    }

    [Fact]
    public void TheSummaryPutsWhatWasPaidBesideWhatItIsWorth()
    {
        var group = new PositionGroup("X");
        group.Refresh(new[] { Lot(1m, 100m, 140m) });

        Assert.Equal("put in $ 100.00 → $ 140.00", group.InvestedToValueSummary);
    }

    [Fact]
    public void AHandPricedPositionSaysSoOnItsSummaryRow()
    {
        // The other half of "no feed carries this asset". A price is present, so
        // nothing is missing from the totals — but it is as old as the last time it
        // was typed, and that was only said on the purchase row underneath, which is
        // collapsed by default.
        var lot = Lot(100m, 2m, 3m);
        lot.IsManualPrice = true;
        lot.ManualPrice = 3m;

        var group = new PositionGroup("AFA");
        group.Refresh(new[] { lot });

        Assert.True(group.IsHandPriced);
        Assert.False(group.NeedsManualPrice);   // nothing is missing; it was supplied
        Assert.Contains("Priced by hand", group.HandPricedNote);
        Assert.Contains("Priced by hand", group.EarningsSentence);
    }

    [Fact]
    public void APositionOnlyPartlyHandPricedSaysWhichPartIsLive()
    {
        var typed = Lot(1m, 100m, 110m);
        typed.IsManualPrice = true;

        var group = new PositionGroup("X");
        group.Refresh(new[] { typed, Lot(1m, 100m, 110m) });

        Assert.True(group.IsHandPriced);
        Assert.Equal("1 of 2 purchases are priced by hand; the rest are live.", group.HandPricedNote);
    }

    [Fact]
    public void ALivePositionCarriesNoHandPricedMarker()
    {
        var group = new PositionGroup("BTC-USD");
        group.Refresh(new[] { Lot(1m, 100m, 110m) });

        Assert.False(group.IsHandPriced);
        Assert.DoesNotContain("hand", group.EarningsSentence);
    }

    [Fact]
    public void PerUnitFiguresAreLabelledRatherThanLeftAsBareAmounts()
    {
        // "$ 2.17" under a total is not self-explanatory: it could be the unit cost,
        // the day's move, or a fee. The label is what makes it one of them.
        var group = new PositionGroup("XAG-GRAM");
        group.Refresh(new[] { Lot(4m, 2m, 3m) });

        Assert.Equal("at $ 2.00 each", group.AverageCostNote);
        Assert.Equal("now $ 3.00 each", group.PerUnitSentence);
    }

    [Fact]
    public void AnUnpricedPositionHasNoPerUnitValueToReport()
    {
        var group = new PositionGroup("AFA");
        group.Refresh(new[] { Lot(100m, 2m, 0m) });

        Assert.Equal("at $ 2.00 each", group.AverageCostNote);
        Assert.Equal(string.Empty, group.PerUnitSentence);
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
        Assert.Equal("—", Lot(1m, 100m, 110m, daysAgo: 73).AnnualizedLabel);
        Assert.Contains("/yr", Lot(1m, 100m, 110m, daysAgo: 120).AnnualizedLabel);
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
    public void ACategoryIgnoresHoldingsItCannotPrice()
    {
        // An unpriced lot is worth zero arithmetically, so counting its cost against
        // that reported the whole of it as a loss — and one symbol the price service
        // does not carry dragged its entire category into the red. That is a claim
        // about a missing quote, not about the market.
        var positions = new[]
        {
            At("BTC-USD", 1m, 100m, 150m),      // priced: +50
            At("AFA", 1000m, 1m, 0m)            // a TEFAS fund with no quote yet
        };
        var map = new Dictionary<string, string>
        {
            ["BTC-USD"] = "Crypto",
            ["AFA"] = "Crypto"
        };

        var crypto = CategoryPerformance.Build(positions, map).Single();

        Assert.Equal(100m, crypto.Cost);
        Assert.Equal(150m, crypto.Value);
        Assert.Equal(50m, crypto.ProfitLoss);
        Assert.Equal(1, crypto.AssetCount);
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
