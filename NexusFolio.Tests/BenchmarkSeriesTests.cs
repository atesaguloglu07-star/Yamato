using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for "would I have done better leaving it in gold".
///
/// The naive answer — take the benchmark's return over the window and scale the
/// starting balance by it — is wrong for any portfolio that was topped up: money
/// added last week gets credited with a year of the benchmark's gains, and on a
/// rising benchmark that alone decides which line comes out on top. So every
/// purchase is matched by a notional purchase of the benchmark on the same day, and
/// these cover that.
/// </summary>
public class BenchmarkSeriesTests
{
    private static PortfolioItem Lot(decimal cost, DateOnly bought) => new()
    {
        Symbol = "BTC-USD",
        Quantity = 1m,
        AveragePrice = cost,
        CurrentPrice = cost,
        PurchaseDate = bought.ToDateTime(TimeOnly.MinValue)
    };

    private static List<PricePoint> Series(params (int Day, decimal Close)[] points) =>
        points.Select(p => new PricePoint(new DateOnly(2026, 1, 1).AddDays(p.Day), p.Close)).ToList();

    private static List<DateOnly> Timeline(int from, int to) =>
        Enumerable.Range(from, to - from + 1).Select(d => new DateOnly(2026, 1, 1).AddDays(d)).ToList();

    private static DateOnly Day(int d) => new DateOnly(2026, 1, 1).AddDays(d);

    [Fact]
    public void ThePurchaseTracksTheBenchmarkFromTheDayItWasMade()
    {
        // $100 in on day 0 at a close of 10; by day 2 the benchmark has doubled.
        var series = PortfolioSeriesBuilder.BuildBenchmark(
            new[] { Lot(100m, Day(0)) },
            Array.Empty<SaleItem>(),
            Series((0, 10m), (1, 15m), (2, 20m)),
            Timeline(0, 2));

        Assert.Equal(100m, series[0].Close);
        Assert.Equal(150m, series[1].Close);
        Assert.Equal(200m, series[2].Close);
    }

    [Fact]
    public void MoneyAddedLaterOnlyEarnsWhatTheBenchmarkDidAfterwards()
    {
        // This is the whole point. The second $100 arrives after the benchmark has
        // already doubled; crediting it with that rise would report $400 on day 2.
        var series = PortfolioSeriesBuilder.BuildBenchmark(
            new[] { Lot(100m, Day(0)), Lot(100m, Day(2)) },
            Array.Empty<SaleItem>(),
            Series((0, 10m), (1, 15m), (2, 20m)),
            Timeline(0, 2));

        Assert.Equal(100m, series[0].Close);   // only the first purchase exists yet
        Assert.Equal(300m, series[2].Close);   // 200 grown + 100 just added
    }

    [Fact]
    public void APurchaseContributesNothingBeforeItWasMade()
    {
        var series = PortfolioSeriesBuilder.BuildBenchmark(
            new[] { Lot(100m, Day(2)) },
            Array.Empty<SaleItem>(),
            Series((0, 10m), (1, 15m), (2, 20m)),
            Timeline(0, 2));

        // Days 0 and 1 have nothing to report, so they are omitted rather than drawn
        // as zero — a line dropping to the axis reads as a crash that never happened.
        Assert.Single(series);
        Assert.Equal(Day(2), series[0].Date);
    }

    [Fact]
    public void ASoldPositionStopsTrackingTheBenchmarkOnTheDayItWasSold()
    {
        // The real portfolio holds cash after a sale, so the notional one must too.
        // Letting the benchmark keep compounding would compare a position that was
        // closed against one that never was.
        var sale = new SaleItem
        {
            Symbol = "BTC-USD",
            Quantity = 1m,
            BuyPrice = 100m,
            SellPrice = 120m,
            PurchaseDate = Day(0).ToDateTime(TimeOnly.MinValue),
            SaleDate = Day(1).ToDateTime(TimeOnly.MinValue)
        };

        var series = PortfolioSeriesBuilder.BuildBenchmark(
            Array.Empty<PortfolioItem>(),
            new[] { sale },
            Series((0, 10m), (1, 15m), (2, 20m)),
            Timeline(0, 2));

        Assert.Equal(150m, series[1].Close);
        Assert.Equal(150m, series[2].Close);   // held flat after the sale
    }

    [Fact]
    public void ASoldPositionStillTracksWhileItWasHeld()
    {
        var sale = new SaleItem
        {
            Symbol = "BTC-USD",
            Quantity = 1m,
            BuyPrice = 100m,
            SellPrice = 120m,
            PurchaseDate = Day(0).ToDateTime(TimeOnly.MinValue),
            SaleDate = Day(2).ToDateTime(TimeOnly.MinValue)
        };

        var series = PortfolioSeriesBuilder.BuildBenchmark(
            Array.Empty<PortfolioItem>(), new[] { sale },
            Series((0, 10m), (1, 15m), (2, 20m)), Timeline(0, 2));

        Assert.Equal(150m, series[1].Close);   // still held, still tracking
    }

    [Fact]
    public void TheCommissionIsPartOfTheMoneyBeingCompared()
    {
        var lot = Lot(100m, Day(0));
        lot.Fee = 10m;

        var series = PortfolioSeriesBuilder.BuildBenchmark(
            new[] { lot }, Array.Empty<SaleItem>(),
            Series((0, 10m), (1, 20m)), Timeline(0, 1));

        Assert.Equal(110m, series[0].Close);
        Assert.Equal(220m, series[1].Close);
    }

    [Fact]
    public void AGapInTheBenchmarksCalendarCarriesTheLastCloseForward()
    {
        // A stock index has no weekends while the portfolio's crypto does. A missing
        // day is not a price of zero.
        var series = PortfolioSeriesBuilder.BuildBenchmark(
            new[] { Lot(100m, Day(0)) },
            Array.Empty<SaleItem>(),
            Series((0, 10m), (3, 20m)),
            Timeline(0, 3));

        Assert.Equal(4, series.Count);
        Assert.Equal(100m, series[1].Close);   // carried forward from day 0
        Assert.Equal(200m, series[3].Close);
    }

    [Fact]
    public void DaysBeforeTheBenchmarkHasAnyPriceAreLeftOut()
    {
        var series = PortfolioSeriesBuilder.BuildBenchmark(
            new[] { Lot(100m, Day(0)) },
            Array.Empty<SaleItem>(),
            Series((2, 10m), (3, 20m)),
            Timeline(0, 3));

        Assert.Equal(2, series.Count);
        Assert.Equal(Day(2), series[0].Date);
    }

    [Fact]
    public void AHoldingOlderThanTheBenchmarkDataIsMeasuredFromTheStartOfTheWindow()
    {
        // Refusing to plot would hide the comparison entirely for a position bought
        // more than a year ago — which is precisely the position most worth
        // comparing. It is measured over the same window the portfolio's own line is
        // drawn over, so the two still answer the same question.
        var series = PortfolioSeriesBuilder.BuildBenchmark(
            new[] { Lot(100m, Day(0)) },
            Array.Empty<SaleItem>(),
            Series((2, 10m), (3, 20m)),
            Timeline(0, 3));

        Assert.Equal(100m, series[0].Close);   // start of the window
        Assert.Equal(200m, series[1].Close);   // doubled from there
    }

    [Fact]
    public void NoBenchmarkDataProducesNoLine()
    {
        Assert.Empty(PortfolioSeriesBuilder.BuildBenchmark(
            new[] { Lot(100m, Day(0)) },
            Array.Empty<SaleItem>(),
            new List<PricePoint>(),
            Timeline(0, 2)));
    }

    [Fact]
    public void AnEmptyPortfolioProducesNoLine()
    {
        Assert.Empty(PortfolioSeriesBuilder.BuildBenchmark(
            Array.Empty<PortfolioItem>(),
            Array.Empty<SaleItem>(),
            Series((0, 10m), (1, 20m)),
            Timeline(0, 1)));
    }
}
