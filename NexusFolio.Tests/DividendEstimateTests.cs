using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for working out what a holding should have been paid in dividends.
///
/// The figure was entered by hand, which meant it was mostly not entered at all: the
/// payment lands in an account weeks after the ex-dividend date and nobody returns
/// to a tracker to record it. On a dividend-paying position held for a year that is
/// a material part of the return simply missing.
///
/// The rule that matters most here is entitlement. A payment belongs to whoever held
/// the asset on its ex-dividend date, so a position bought the day after earns
/// nothing from it however soon after it settled.
/// </summary>
public class DividendEstimateTests
{
    private static PortfolioItem Lot(string symbol, decimal quantity, int boughtDaysAgo, decimal recorded = 0m) => new()
    {
        Id = 1,
        Symbol = symbol,
        CompanyName = symbol,
        Quantity = quantity,
        AveragePrice = 10m,
        CurrentPrice = 12m,
        DividendIncome = recorded,
        PurchaseDate = DateTime.Now.AddDays(-boughtDaysAgo)
    };

    private static Dictionary<string, IReadOnlyList<DividendPayment>> Payments(
        string symbol, params DividendPayment[] payments) =>
        new(StringComparer.OrdinalIgnoreCase) { [symbol] = payments };

    private static DividendPayment Paid(int daysAgo, decimal perUnit, string currency = "USD") =>
        new(DateOnly.FromDateTime(DateTime.Now.AddDays(-daysAgo)), perUnit, currency);

    private static List<DividendEstimate> Build(
        IReadOnlyList<PortfolioItem> positions,
        IReadOnlyDictionary<string, IReadOnlyList<DividendPayment>> payments,
        Func<string, DateOnly, decimal?>? rateOn = null) =>
        DividendEstimate.Build(positions, payments, rateOn ?? ((_, _) => 1m));

    [Fact]
    public void EachPaymentIsMultipliedByTheUnitsHeld()
    {
        var rows = Build(
            new[] { Lot("KO", 100m, boughtDaysAgo: 200) },
            Payments("KO", Paid(150, 0.25m), Paid(60, 0.25m)));

        var row = Assert.Single(rows);

        Assert.Equal(50m, row.Estimated);      // 2 payments × 0.25 × 100
        Assert.Equal(2, row.PaymentCount);
    }

    [Fact]
    public void APaymentBeforeThePurchaseDateIsNotEarned()
    {
        // Entitlement follows the ex-dividend date. Buying the day after it does not
        // earn that payment, however soon after it settled.
        var rows = Build(
            new[] { Lot("KO", 100m, boughtDaysAgo: 100) },
            Payments("KO", Paid(150, 0.25m), Paid(60, 0.25m)));

        var row = Assert.Single(rows);

        Assert.Equal(25m, row.Estimated);
        Assert.Equal(1, row.PaymentCount);
    }

    [Fact]
    public void APaymentOnTheDayOfPurchaseCounts()
    {
        // Buying on the ex-date does entitle you to it, so the boundary is inclusive.
        var rows = Build(
            new[] { Lot("KO", 10m, boughtDaysAgo: 30) },
            Payments("KO", Paid(30, 1m)));

        Assert.Equal(10m, Assert.Single(rows).Estimated);
    }

    [Fact]
    public void AForeignPaymentIsConvertedAtTheRateOnTheDayItWasPaid()
    {
        // A lira dividend from last year was worth what it was worth then; using
        // today's rate would restate a past payment at a rate that never applied.
        var rows = Build(
            new[] { Lot("THYAO.IS", 100m, boughtDaysAgo: 200) },
            Payments("THYAO.IS", Paid(100, 4m, "TRY")),
            rateOn: (currency, _) => currency == "TRY" ? 40m : 1m);

        Assert.Equal(10m, Assert.Single(rows).Estimated);   // 4 lira ÷ 40 × 100 units
    }

    [Fact]
    public void APaymentWhoseRateIsUnknownIsSkippedRatherThanGuessed()
    {
        var rows = Build(
            new[] { Lot("THYAO.IS", 100m, boughtDaysAgo: 200, recorded: 5m) },
            Payments("THYAO.IS", Paid(100, 4m, "TRY")),
            rateOn: (_, _) => null);

        // Nothing could be valued, so nothing is proposed.
        Assert.Empty(rows);
    }

    [Fact]
    public void OnlyHoldingsWhereTheFigureWouldChangeAreListed()
    {
        // The point is to surface what is missing. A row proposing the number that is
        // already there is noise.
        var rows = Build(
            new[] { Lot("KO", 100m, boughtDaysAgo: 200, recorded: 50m) },
            Payments("KO", Paid(150, 0.25m), Paid(60, 0.25m)));

        Assert.Empty(rows);
    }

    [Fact]
    public void ACentOfDriftIsRoundingRatherThanAFinding()
    {
        var rows = Build(
            new[] { Lot("KO", 100m, boughtDaysAgo: 200, recorded: 49.995m) },
            Payments("KO", Paid(60, 0.5m)));

        Assert.Empty(rows);
    }

    [Fact]
    public void AnAssetThatPaysNothingProducesNoRow()
    {
        // Crypto and commodities never do, and a list of them would bury the ones
        // that matter.
        Assert.Empty(Build(
            new[] { Lot("BTC-USD", 1m, boughtDaysAgo: 200) },
            new Dictionary<string, IReadOnlyList<DividendPayment>>()));
    }

    [Fact]
    public void AHandPricedHoldingIsSkipped()
    {
        // No feed carries it, so there is no payment history to read either.
        var manual = Lot("AFA", 100m, boughtDaysAgo: 200);
        manual.IsManualPrice = true;

        Assert.Empty(Build(new[] { manual }, Payments("AFA", Paid(60, 1m))));
    }

    [Fact]
    public void TheDifferenceAgainstWhatIsRecordedIsShownEitherWay()
    {
        var missing = Assert.Single(Build(
            new[] { Lot("KO", 100m, boughtDaysAgo: 200, recorded: 10m) },
            Payments("KO", Paid(60, 0.5m))));

        Assert.Equal(40m, missing.Difference);
        Assert.Equal("+$ 40.00", missing.DifferenceFormatted);

        // And when the recorded figure is larger — a payment the source does not know
        // about, or a hand-entered total from a statement.
        var over = Assert.Single(Build(
            new[] { Lot("KO", 100m, boughtDaysAgo: 200, recorded: 80m) },
            Payments("KO", Paid(60, 0.5m))));

        Assert.Equal(-30m, over.Difference);
        Assert.Equal("-$ 30.00", over.DifferenceFormatted);
    }

    [Fact]
    public void RowsAreOrderedByHowMuchIsAtStake()
    {
        var big = Lot("KO", 1000m, boughtDaysAgo: 200);
        var small = Lot("PG", 10m, boughtDaysAgo: 200);
        small.Id = 2;

        var payments = new Dictionary<string, IReadOnlyList<DividendPayment>>(StringComparer.OrdinalIgnoreCase)
        {
            ["KO"] = new[] { Paid(60, 0.5m) },
            ["PG"] = new[] { Paid(60, 0.5m) }
        };

        var rows = Build(new[] { small, big }, payments);

        Assert.Equal("KO", rows[0].Symbol);
    }

    // --- Which assets are worth asking about ------------------------------

    [Theory]
    [InlineData("BTC-USD")]      // crypto pair
    [InlineData("ETH-EUR")]
    [InlineData("GC=F")]         // futures
    [InlineData("TRY=X")]        // currency pair
    [InlineData("^GSPC")]        // index level
    [InlineData("XAU-GRAM")]     // catalog invention priced off a futures contract
    [InlineData("")]
    public void AssetsThatCannotPayADividendAreNotAskedAbout(string symbol)
    {
        // Each one skipped is a request that cannot sit on a twenty-second timeout.
        Assert.False(DividendEstimate.CanPayDividends(symbol));
    }

    [Theory]
    [InlineData("THYAO.IS")]
    [InlineData("KO")]
    [InlineData("BRK-B")]        // a dash, but not a currency pair
    [InlineData("VFIAX")]
    public void SharesAndFundsAreWorthAsking(string symbol)
    {
        Assert.True(DividendEstimate.CanPayDividends(symbol));
    }

    [Fact]
    public void TheSummaryNamesTheLastPaymentDate()
    {
        var row = Assert.Single(Build(
            new[] { Lot("KO", 100m, boughtDaysAgo: 200) },
            Payments("KO", Paid(150, 0.25m), Paid(60, 0.25m))));

        Assert.Contains("2 payments since you bought", row.PaymentSummary);
        Assert.Contains("last", row.PaymentSummary);
    }
}
