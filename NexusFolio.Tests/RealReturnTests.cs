using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for measuring purchasing power rather than balance.
///
/// The two are not the same thing in Turkey, and the gap is not a rounding error:
/// money that grew 40% over a year of 60% inflation bought less at the end of it
/// than at the start. Every other figure in the app answers "how many lira do I
/// have"; these cover the one that answers "can I buy more than I could before".
/// </summary>
public class RealReturnTests
{
    private static PortfolioItem Lot(decimal costUsd, decimal valueUsd, int daysAgo) => new()
    {
        Symbol = "THYAO.IS",
        CompanyName = "Turkish Airlines",
        Quantity = 1m,
        AveragePrice = costUsd,
        CurrentPrice = valueUsd,
        PurchaseDate = DateTime.Now.AddDays(-daysAgo)
    };

    /// <summary>A rate that never moves, so inflation is the only thing being measured.</summary>
    private static Func<DateOnly, decimal?> FlatRate(decimal rate) => _ => rate;

    private static RealReturn Build(
        IReadOnlyList<PortfolioItem> positions,
        decimal inflation,
        decimal rate = 40m,
        IReadOnlyList<SaleItem>? sales = null) =>
        RealReturn.Build(
            positions,
            sales ?? Array.Empty<SaleItem>(),
            FlatRate(rate),
            rate,
            inflation,
            DateTime.Now);

    [Fact]
    public void APortfolioUpOnPaperCanStillBeBehindInRealTerms()
    {
        // The case the card exists for: 40% nominal over a year of 60% inflation.
        var result = Build(new[] { Lot(100m, 140m, daysAgo: 365) }, inflation: 60m);

        Assert.True(result.NominalGainTry > 0);
        Assert.True(result.RealGainTry < 0);
        Assert.False(result.IsAhead);
    }

    [Fact]
    public void BeatingInflationShowsAsARealGain()
    {
        var result = Build(new[] { Lot(100m, 200m, daysAgo: 365) }, inflation: 60m);

        // 100 → 200 against a break-even of 160.
        Assert.Equal(4000m, Math.Round(result.InvestedTry, 0));          // 100 × 40
        Assert.Equal(6400m, Math.Round(result.InflationAdjustedTry, 0)); // × 1.60
        Assert.Equal(8000m, Math.Round(result.ValueTry, 0));
        Assert.Equal(1600m, Math.Round(result.RealGainTry, 0));
        Assert.True(result.IsAhead);
    }

    [Fact]
    public void InflationIsCompoundedOverTheActualTimeHeldNotWholeYears()
    {
        // Rounding to whole years would report no inflation at all on anything held
        // under twelve months, which is most of a young portfolio.
        var halfYear = Build(new[] { Lot(100m, 100m, daysAgo: 182) }, inflation: 100m);

        // 100% a year compounds to about 41% over half of one, not 0% and not 100%.
        var ratio = halfYear.InflationAdjustedTry / halfYear.InvestedTry;

        Assert.True(ratio > 1.39m && ratio < 1.43m, $"Expected about 1.41, got {ratio}");
    }

    [Fact]
    public void APurchaseMadeTodayHasNotBeenEatenIntoYet()
    {
        var result = Build(new[] { Lot(100m, 100m, daysAgo: 0) }, inflation: 60m);

        Assert.Equal(result.InvestedTry, result.InflationAdjustedTry);
        Assert.Equal(0m, result.RealGainTry);
    }

    [Fact]
    public void EachPurchaseIsChargedInflationForItsOwnHoldingPeriod()
    {
        // An old purchase has had longer to be eroded than a new one, and averaging
        // the two holding periods would understate the older one.
        var result = Build(new[]
        {
            Lot(100m, 100m, daysAgo: 365),
            Lot(100m, 100m, daysAgo: 0)
        }, inflation: 100m);

        // 100 doubled + 100 untouched = 300, against 200 put in.
        Assert.Equal(8000m, Math.Round(result.InvestedTry, 0));
        Assert.Equal(12000m, Math.Round(result.InflationAdjustedTry, 0));
    }

    [Fact]
    public void PurchasesAreConvertedAtTheRateOnTheirOwnDate()
    {
        // Converting everything at today's rate would fold the entire currency move
        // into the inflation figure and make the two impossible to tell apart.
        var old = Lot(100m, 100m, daysAgo: 300);
        var recent = Lot(100m, 100m, daysAgo: 10);

        var result = RealReturn.Build(
            new[] { old, recent },
            Array.Empty<SaleItem>(),
            date => date < DateOnly.FromDateTime(DateTime.Now.AddDays(-100)) ? 30m : 48m,
            48m,
            annualInflationPercent: 0.0001m,   // effectively off, so only the rates show
            DateTime.Now);

        // 100 × 30 + 100 × 48, not 200 × 48.
        Assert.Equal(7800m, Math.Round(result.InvestedTry, 0));
    }

    [Fact]
    public void SaleProceedsAreCountedAsCashAndDoNotGrow()
    {
        // Cash sitting in an account does not compound, and crediting it as though it
        // did is exactly the illusion that makes selling into a weakening currency
        // feel safe.
        var sale = new SaleItem
        {
            Symbol = "THYAO.IS",
            Quantity = 1m,
            BuyPrice = 100m,
            SellPrice = 150m,
            PurchaseDate = DateTime.Now.AddDays(-365),
            SaleDate = DateTime.Now.AddDays(-180)
        };

        var result = Build(Array.Empty<PortfolioItem>(), inflation: 100m, sales: new[] { sale });

        Assert.Equal(4000m, Math.Round(result.InvestedTry, 0));           // 100 × 40
        Assert.Equal(8000m, Math.Round(result.InflationAdjustedTry, 0));  // doubled over the year
        Assert.Equal(6000m, Math.Round(result.ValueTry, 0));              // 150 × 40, flat since

        Assert.True(result.RealGainTry < 0);
    }

    [Fact]
    public void NoRateEntersNoComparison()
    {
        // An inflation figure nobody supplied would be a guess presented as a
        // measurement, so nothing is shown until one is.
        var result = Build(new[] { Lot(100m, 140m, daysAgo: 365) }, inflation: 0m);

        Assert.False(result.HasData);
        Assert.Equal(string.Empty, result.Verdict);
    }

    [Fact]
    public void AnUnknownExchangeRateLeavesThePositionOut()
    {
        var result = RealReturn.Build(
            new[] { Lot(100m, 140m, daysAgo: 365) },
            Array.Empty<SaleItem>(),
            _ => null,
            40m,
            60m,
            DateTime.Now);

        Assert.False(result.HasData);
        Assert.Equal(0, result.Contributions);
    }

    [Fact]
    public void AnUnpricedHoldingIsNotMeasured()
    {
        // There is no value to compare against what it should be worth.
        var result = Build(new[] { Lot(100m, 0m, daysAgo: 365) }, inflation: 60m);

        Assert.False(result.HasData);
    }

    [Fact]
    public void TheVerdictNamesBothTheBreakEvenAndWhatYouActuallyHave()
    {
        var result = Build(new[] { Lot(100m, 200m, daysAgo: 365) }, inflation: 60m);

        Assert.Contains("You put in ₺ 4,000.00", result.Verdict);
        Assert.Contains("₺ 6,400.00 today", result.Verdict);
        Assert.Contains("it is ₺ 8,000.00", result.Verdict);
        Assert.Contains("₺ 1,600.00 ahead of", result.Verdict);
    }

    [Fact]
    public void TheVerdictReadsAsPlainEnglishWhenYouAreBehind()
    {
        // A signed figure beside "behind" is a double negative: "-₺48.63 behind where
        // you started" says the opposite of what it means.
        var result = Build(new[] { Lot(100m, 100m, daysAgo: 365) }, inflation: 60m);

        Assert.Contains("behind where you started", result.Verdict);
        Assert.DoesNotContain("-₺", result.Verdict);
    }

    [Fact]
    public void TheCommissionIsPartOfWhatWasPutIn()
    {
        var lot = Lot(100m, 140m, daysAgo: 365);
        lot.Fee = 10m;

        var result = Build(new[] { lot }, inflation: 60m);

        Assert.Equal(4400m, Math.Round(result.InvestedTry, 0));   // (100 + 10) × 40
    }

    [Fact]
    public void TheRealGainIsAlsoReportedInDollars()
    {
        var result = Build(new[] { Lot(100m, 200m, daysAgo: 365) }, inflation: 60m, rate: 40m);

        Assert.Equal(40m, Math.Round(result.RealGainUsd, 2));   // 1600 lira at 40
    }

    [Fact]
    public void NothingHeldMeansNothingToMeasure()
    {
        Assert.False(Build(Array.Empty<PortfolioItem>(), inflation: 60m).HasData);
    }
}
