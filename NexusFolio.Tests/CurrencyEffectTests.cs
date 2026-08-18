using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for separating "the asset moved" from "the lira moved".
///
/// A portfolio kept in dollars reports both as one number, and for a Borsa Istanbul
/// holding that number answers the wrong question: a share can be up 30% in lira and
/// down in dollars over the same weeks. One of those is a decision about a company,
/// the other about a currency, and averaging them together improves neither.
/// </summary>
public class CurrencyEffectTests
{
    private static PortfolioItem Lot(
        string symbol, decimal quantity, decimal costUsd, decimal currentUsd, int daysAgo = 60) => new()
    {
        Symbol = symbol,
        CompanyName = symbol,
        Quantity = quantity,
        AveragePrice = costUsd,
        CurrentPrice = currentUsd,
        PurchaseDate = DateTime.Now.AddDays(-daysAgo)
    };

    /// <summary>A flat rate series, so the rate on any purchase date is known and fixed.</summary>
    private static Dictionary<string, IReadOnlyList<PricePoint>> Rates(string currency, decimal rate)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var points = Enumerable.Range(0, 400)
            .Select(d => new PricePoint(today.AddDays(-399 + d), rate))
            .ToList();

        return new Dictionary<string, IReadOnlyList<PricePoint>>(StringComparer.OrdinalIgnoreCase)
        {
            [currency] = points
        };
    }

    private static List<CurrencyEffect> Build(
        IReadOnlyList<PortfolioItem> positions,
        string currency,
        decimal rateThen,
        decimal rateNow) =>
        CurrencyEffect.Build(
            positions,
            symbol => symbol.EndsWith(".IS", StringComparison.OrdinalIgnoreCase) ? currency : "USD",
            Rates(currency, rateThen),
            _ => rateNow);

    [Fact]
    public void TheTwoPartsAlwaysAddBackUpToTheTotal()
    {
        // The whole breakdown is worthless if its parts do not sum to the figure
        // shown everywhere else in the app.
        var row = Assert.Single(Build(new[] { Lot("THYAO.IS", 100m, 5m, 6m) }, "TRY", 32m, 48m));

        Assert.Equal(row.Total, row.FromAsset + row.FromCurrency);
        Assert.Equal(100m, row.Total);   // 600 value − 500 cost
    }

    [Fact]
    public void AWeakeningCurrencyShowsAsALossEvenWhileTheAssetGained()
    {
        // Bought at 32 lira to the dollar, now 48. The dollar value of the same lira
        // is down a third, and that third is what this row exists to name.
        var row = Assert.Single(Build(new[] { Lot("THYAO.IS", 100m, 5m, 6m) }, "TRY", 32m, 48m));

        Assert.True(row.FromCurrency < 0);
        Assert.Equal(-166.67m, Math.Round(row.FromCurrency, 2));   // 500 × (32/48 − 1)
        Assert.Equal(266.67m, Math.Round(row.FromAsset, 2));
    }

    [Fact]
    public void AnUnchangedRateLeavesTheWholeReturnWithTheAsset()
    {
        var row = Assert.Single(Build(new[] { Lot("THYAO.IS", 100m, 5m, 6m) }, "TRY", 40m, 40m));

        Assert.Equal(0m, row.FromCurrency);
        Assert.Equal(100m, row.FromAsset);
    }

    [Fact]
    public void AStrengtheningCurrencyAddsToTheDollarReturn()
    {
        var row = Assert.Single(Build(new[] { Lot("THYAO.IS", 100m, 5m, 5m) }, "TRY", 48m, 32m));

        // The asset went nowhere in lira; every dollar of the gain came from the rate.
        Assert.True(row.FromCurrency > 0);
        Assert.Equal(250m, Math.Round(row.FromCurrency, 2));       // 500 × (48/32 − 1)
    }

    [Fact]
    public void AHoldingCanBeUpInLiraAndDownInDollars()
    {
        // The case the whole card exists for. 500 dollars in, 450 out, but in lira it
        // went from 16,000 to 21,600 — a 35% gain that reads as a loss on every other
        // screen in the app.
        var row = Assert.Single(Build(new[] { Lot("THYAO.IS", 100m, 5m, 4.5m) }, "TRY", 32m, 48m));

        Assert.True(row.Total < 0);
        Assert.True(row.FromAsset > 0);
        Assert.True(row.FromCurrency < 0);
        Assert.Contains("gained", row.Verdict);
        Assert.Contains("cost you", row.Verdict);
    }

    [Fact]
    public void DollarDenominatedHoldingsAreLeftOutEntirely()
    {
        // There is no exchange rate in their return, and a row of zeroes on every
        // crypto holding would bury the handful that mean something.
        var rows = Build(new[] { Lot("BTC-USD", 1m, 100m, 150m), Lot("THYAO.IS", 100m, 5m, 6m) },
                         "TRY", 32m, 48m);

        Assert.Equal("THYAO.IS", Assert.Single(rows).Symbol);
    }

    [Fact]
    public void HandPricedAndUnpricedHoldingsAreSkipped()
    {
        // A hand-typed price has no market rate behind it, and an unpriced one has no
        // value to split at all.
        var manual = Lot("AFA.IS", 100m, 2m, 3m);
        manual.IsManualPrice = true;

        var rows = Build(new[] { manual, Lot("GONE.IS", 10m, 1m, 0m) }, "TRY", 32m, 48m);

        Assert.Empty(rows);
    }

    [Fact]
    public void SeveralPurchasesAverageTheirRatesByCostNotByCount()
    {
        // Two purchases, one nine times the size of the other. Counting each once
        // would put the average rate halfway between them; weighting by cost puts it
        // where the money actually went in.
        var big = Lot("THYAO.IS", 900m, 1m, 1m, daysAgo: 300);
        var small = Lot("THYAO.IS", 100m, 1m, 1m, daysAgo: 10);

        var today = DateOnly.FromDateTime(DateTime.Now);
        var points = Enumerable.Range(0, 400)
            .Select(d => today.AddDays(-399 + d))
            .Select(date => new PricePoint(date, date < today.AddDays(-100) ? 30m : 50m))
            .ToList();

        var history = new Dictionary<string, IReadOnlyList<PricePoint>>(StringComparer.OrdinalIgnoreCase)
        {
            ["TRY"] = points
        };

        var row = Assert.Single(CurrencyEffect.Build(
            new[] { big, small }, _ => "TRY", history, _ => 50m));

        // (900 × 30 + 100 × 50) / 1000 = 32, not the unweighted 40.
        Assert.Equal(32m, Math.Round(row.RateAtPurchase, 4));
    }

    [Fact]
    public void AMissingRateIsReportedAsUnknownRatherThanFilledIn()
    {
        // Falling back to today's rate would claim the currency had not moved at all,
        // which is a specific and wrong answer where none is available.
        var rows = CurrencyEffect.Build(
            new[] { Lot("THYAO.IS", 100m, 5m, 6m) },
            _ => "TRY",
            new Dictionary<string, IReadOnlyList<PricePoint>>(),
            _ => 48m);

        var row = Assert.Single(rows);

        Assert.False(row.IsMeasurable);
        Assert.Equal(0m, row.FromCurrency);
        Assert.Equal(row.Total, row.FromAsset);
        Assert.Contains("unknown", row.RateSummary);
        Assert.Equal(string.Empty, row.Verdict);
    }

    [Fact]
    public void TheCommissionIsPartOfTheCostBeingSplit()
    {
        var lot = Lot("THYAO.IS", 100m, 5m, 6m);
        lot.Fee = 2.50m;

        var row = Assert.Single(Build(new[] { lot }, "TRY", 40m, 40m));

        Assert.Equal(502.50m, row.Cost);
        Assert.Equal(97.50m, row.Total);
    }

    [Fact]
    public void RowsAreOrderedByHowMuchIsInThem()
    {
        var rows = Build(new[]
        {
            Lot("SMALL.IS", 1m, 10m, 10m),
            Lot("BIG.IS", 100m, 10m, 10m)
        }, "TRY", 40m, 40m);

        Assert.Equal("BIG.IS", rows[0].Symbol);
    }

    [Fact]
    public void AnEmptyPortfolioProducesNoRows()
    {
        Assert.Empty(Build(Array.Empty<PortfolioItem>(), "TRY", 32m, 48m));
    }
}
