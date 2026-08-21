using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for rebuilding portfolio history.
///
/// The hard part is not the arithmetic, it is the calendars: a stock trades ~252
/// days a year, crypto trades 365, and exchange rates are published on their own
/// schedule. A naive exact-date join drops most days and draws a chart full of
/// holes. These tests pin the alignment rules down.
/// </summary>
public class PortfolioSeriesBuilderTests
{
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    private static SymbolSeries Series(string symbol, string currency, params (int m, int d, decimal close)[] points) =>
        new()
        {
            Symbol = symbol,
            Currency = currency,
            Points = points.Select(p => new PricePoint(D(2026, p.m, p.d), p.close)).ToList()
        };

    private static PortfolioItem Position(string symbol, decimal quantity, decimal cost, DateOnly purchased) => new()
    {
        Symbol = symbol,
        CompanyName = symbol,
        Quantity = quantity,
        AveragePrice = cost,
        PurchaseDate = purchased.ToDateTime(TimeOnly.MinValue)
    };

    // --- CloseOn -----------------------------------------------------------

    [Fact]
    public void CloseOn_ReturnsThePriceOfTheDayItself()
    {
        var points = Series("X", "USD", (1, 5, 10m), (1, 6, 11m)).Points;

        Assert.Equal(11m, PortfolioSeriesBuilder.CloseOn(points, D(2026, 1, 6)));
    }

    [Fact]
    public void CloseOn_CarriesTheLastKnownPriceOverAGap()
    {
        // Friday close, then Saturday and Sunday. A weekend does not make a stock
        // worthless; it keeps Friday's price.
        var points = Series("X", "USD", (1, 2, 10m), (1, 5, 12m)).Points;

        Assert.Equal(10m, PortfolioSeriesBuilder.CloseOn(points, D(2026, 1, 3)));
        Assert.Equal(10m, PortfolioSeriesBuilder.CloseOn(points, D(2026, 1, 4)));
        Assert.Equal(12m, PortfolioSeriesBuilder.CloseOn(points, D(2026, 1, 5)));
    }

    [Fact]
    public void CloseOn_ReturnsNullBeforeTheSeriesStarts()
    {
        // Genuinely unknown. Inventing a value here would draw a price that never existed.
        var points = Series("X", "USD", (1, 5, 10m)).Points;

        Assert.Null(PortfolioSeriesBuilder.CloseOn(points, D(2026, 1, 4)));
    }

    [Fact]
    public void CloseOn_ReturnsNullForAnEmptySeries()
    {
        Assert.Null(PortfolioSeriesBuilder.CloseOn(Array.Empty<PricePoint>(), D(2026, 1, 1)));
    }

    // --- ToUsd -------------------------------------------------------------

    [Fact]
    public void ToUsd_LeavesADollarSeriesAlone()
    {
        var series = Series("AAPL", "USD", (1, 5, 200m));

        Assert.Same(series, PortfolioSeriesBuilder.ToUsd(series, Array.Empty<PricePoint>()));
    }

    [Fact]
    public void ToUsd_DividesByTheRateOfThatDay()
    {
        var series = Series("THYAO.IS", "TRY", (1, 5, 300m), (1, 6, 320m));
        var rates = Series("TRY=X", "TRY", (1, 5, 30m), (1, 6, 32m)).Points;

        var usd = PortfolioSeriesBuilder.ToUsd(series, rates);

        Assert.Equal(10m, usd.Points[0].Close);
        Assert.Equal(10m, usd.Points[1].Close);
        Assert.Equal("USD", usd.Currency);
    }

    [Fact]
    public void ToUsd_CarriesTheRateForwardWhenCalendarsDoNotAlign()
    {
        // Real behaviour: only 3 of 5 recent days had a matching FX date. Without
        // carrying the rate forward those days would vanish from the chart.
        var series = Series("THYAO.IS", "TRY", (1, 5, 300m), (1, 6, 300m), (1, 7, 300m));
        var rates = Series("TRY=X", "TRY", (1, 5, 30m)).Points;

        var usd = PortfolioSeriesBuilder.ToUsd(series, rates);

        Assert.Equal(3, usd.Points.Count);
        Assert.All(usd.Points, p => Assert.Equal(10m, p.Close));
    }

    [Fact]
    public void ToUsd_DropsDaysBeforeAnyRateIsKnown()
    {
        // Converting at a guessed rate would silently distort the whole chart.
        var series = Series("THYAO.IS", "TRY", (1, 4, 300m), (1, 5, 300m));
        var rates = Series("TRY=X", "TRY", (1, 5, 30m)).Points;

        var usd = PortfolioSeriesBuilder.ToUsd(series, rates);

        Assert.Equal(D(2026, 1, 5), Assert.Single(usd.Points).Date);
    }

    // --- TimelineOf --------------------------------------------------------

    [Fact]
    public void TimelineOf_UnionsTheCalendarsAndSorts()
    {
        var stock = Series("AAPL", "USD", (1, 5, 1m), (1, 6, 1m));
        var crypto = Series("BTC-USD", "USD", (1, 4, 1m), (1, 5, 1m), (1, 7, 1m));

        var timeline = PortfolioSeriesBuilder.TimelineOf(new[] { stock, crypto }, D(2026, 1, 1), D(2026, 12, 31));

        Assert.Equal(new[] { D(2026, 1, 4), D(2026, 1, 5), D(2026, 1, 6), D(2026, 1, 7) }, timeline);
    }

    [Fact]
    public void TimelineOf_RespectsTheRequestedWindow()
    {
        var series = Series("X", "USD", (1, 1, 1m), (1, 5, 1m), (1, 9, 1m));

        var timeline = PortfolioSeriesBuilder.TimelineOf(new[] { series }, D(2026, 1, 4), D(2026, 1, 6));

        Assert.Equal(D(2026, 1, 5), Assert.Single(timeline));
    }

    // --- Build -------------------------------------------------------------

    [Fact]
    public void Build_MultipliesQuantityByThePriceOfEachDay()
    {
        var positions = new[] { Position("AAPL", 2m, 100m, D(2026, 1, 1)) };
        var series = new Dictionary<string, SymbolSeries>
        {
            ["AAPL"] = Series("AAPL", "USD", (1, 5, 100m), (1, 6, 120m))
        };
        var timeline = new[] { D(2026, 1, 5), D(2026, 1, 6) };

        var points = PortfolioSeriesBuilder.Build(positions, Array.Empty<SaleItem>(), series, timeline);

        Assert.Equal(200m, points[0].Value);
        Assert.Equal(240m, points[1].Value);
        Assert.All(points, p => Assert.Equal(200m, p.Cost));
    }

    [Fact]
    public void Build_CountsTheCommissionInTheCostLine()
    {
        // The history's cost line has to be built the same way as the live one, and the
        // live one includes the commission. It did not here, so the two sat apart by
        // the fees: the chart showed a gain the size of the commission that no holding
        // had earned, and every period return inherited it.
        var positions = new[] { Position("AAPL", 2m, 100m, D(2026, 1, 1)) };
        positions[0].Fee = 5m;

        var series = new Dictionary<string, SymbolSeries>
        {
            ["AAPL"] = Series("AAPL", "USD", (1, 5, 100m))
        };

        var points = PortfolioSeriesBuilder.Build(
            positions, Array.Empty<SaleItem>(), series, new[] { D(2026, 1, 5) });

        Assert.Equal(205m, points[0].Cost);

        // Flat on the price, and $5 down once the commission is counted — which is
        // what the account statement says.
        Assert.Equal(200m, points[0].Value);
        Assert.Equal(-5m, points[0].ProfitLoss);
    }

    [Fact]
    public void Build_IgnoresAPositionBeforeItWasBought()
    {
        // Owning nothing on a date must not show as a loss, and must not add cost.
        var positions = new[] { Position("AAPL", 1m, 100m, D(2026, 1, 6)) };
        var series = new Dictionary<string, SymbolSeries>
        {
            ["AAPL"] = Series("AAPL", "USD", (1, 5, 100m), (1, 6, 100m))
        };

        var points = PortfolioSeriesBuilder.Build(positions, Array.Empty<SaleItem>(), series, new[] { D(2026, 1, 5), D(2026, 1, 6) });

        var only = Assert.Single(points);
        Assert.Equal(D(2026, 1, 6), only.Date);
        Assert.Equal(100m, only.Cost);
    }

    [Fact]
    public void Build_AddsUpSeveralPositions()
    {
        var positions = new[]
        {
            Position("AAPL", 2m, 100m, D(2026, 1, 1)),
            Position("BTC-USD", 0.5m, 40000m, D(2026, 1, 1))
        };
        var series = new Dictionary<string, SymbolSeries>
        {
            ["AAPL"] = Series("AAPL", "USD", (1, 5, 150m)),
            ["BTC-USD"] = Series("BTC-USD", "USD", (1, 5, 50000m))
        };

        var point = Assert.Single(PortfolioSeriesBuilder.Build(positions, Array.Empty<SaleItem>(), series, new[] { D(2026, 1, 5) }));

        Assert.Equal(25300m, point.Value);   // 2*150 + 0.5*50000
        Assert.Equal(20200m, point.Cost);    // 2*100 + 0.5*40000
        Assert.Equal(5100m, point.ProfitLoss);
    }

    [Fact]
    public void Build_HoldsHandPricedAssetsFlat()
    {
        // TEFAS funds have no history anywhere, so they contribute a constant.
        var position = Position("AFA", 1000m, 0.40m, D(2026, 1, 1));
        position.IsManualPrice = true;
        position.ManualPrice = 0.52m;

        var points = PortfolioSeriesBuilder.Build(
            new[] { position },
            Array.Empty<SaleItem>(),
            new Dictionary<string, SymbolSeries>(),
            new[] { D(2026, 1, 5), D(2026, 1, 6) });

        Assert.Equal(2, points.Count);
        Assert.All(points, p => Assert.Equal(520m, p.Value));
        Assert.All(points, p => Assert.Equal(400m, p.Cost));
    }

    [Fact]
    public void Build_CarriesAPriceForwardAcrossAGap()
    {
        var positions = new[] { Position("AAPL", 1m, 100m, D(2026, 1, 1)) };
        var series = new Dictionary<string, SymbolSeries>
        {
            ["AAPL"] = Series("AAPL", "USD", (1, 5, 150m))
        };

        var points = PortfolioSeriesBuilder.Build(positions, Array.Empty<SaleItem>(), series, new[] { D(2026, 1, 5), D(2026, 1, 6) });

        Assert.Equal(2, points.Count);
        Assert.Equal(150m, points[1].Value); // weekend keeps Friday's price
    }

    [Fact]
    public void Build_SkipsDaysWhereNothingCanBePriced()
    {
        // Drawing 0 here would show a crash that never happened.
        var positions = new[] { Position("AAPL", 1m, 100m, D(2026, 1, 1)) };
        var series = new Dictionary<string, SymbolSeries>
        {
            ["AAPL"] = Series("AAPL", "USD", (1, 6, 150m))
        };

        var point = Assert.Single(
            PortfolioSeriesBuilder.Build(positions, Array.Empty<SaleItem>(), series, new[] { D(2026, 1, 5), D(2026, 1, 6) }));

        Assert.Equal(D(2026, 1, 6), point.Date);
    }

    [Fact]
    public void Build_LeavesOutBothSidesOfAnUnpricedHolding()
    {
        var positions = new[]
        {
            Position("AAPL", 1m, 100m, D(2026, 1, 1)),
            Position("MISSING", 1m, 50m, D(2026, 1, 1))
        };
        var series = new Dictionary<string, SymbolSeries>
        {
            ["AAPL"] = Series("AAPL", "USD", (1, 5, 150m))
        };

        var point = Assert.Single(PortfolioSeriesBuilder.Build(positions, Array.Empty<SaleItem>(), series, new[] { D(2026, 1, 5) }));

        // A holding that cannot be priced is left out of both lines rather than
        // counted as cost against a value of nothing. Counting one side alone booked
        // its whole cost as a loss: AAPL is genuinely up $50, but including MISSING's
        // $50 cost with no value against it reported the day as exactly break-even —
        // a market movement that never happened, and one that fed straight into every
        // period return measured from the gap between the two lines.
        Assert.Equal(150m, point.Value);
        Assert.Equal(100m, point.Cost);
        Assert.Equal(50m, point.ProfitLoss);
    }

    [Fact]
    public void Build_ReturnsNothingForAnEmptyPortfolio()
    {
        Assert.Empty(PortfolioSeriesBuilder.Build(
            Array.Empty<PortfolioItem>(),
            Array.Empty<SaleItem>(),
            new Dictionary<string, SymbolSeries>(),
            new[] { D(2026, 1, 5) }));
    }

    // --- Sold positions in history -----------------------------------------
    //
    // These cover a real defect: the chart was built from open positions only, so
    // selling an asset held for six months redrew those six months as if it had
    // never been owned. History has to reflect what was actually held.

    private static SaleItem Sale(string symbol, decimal quantity, decimal buy, decimal sell,
                                 DateOnly bought, DateOnly sold) => new()
    {
        Symbol = symbol,
        CompanyName = symbol,
        Quantity = quantity,
        BuyPrice = buy,
        SellPrice = sell,
        PurchaseDate = bought.ToDateTime(TimeOnly.MinValue),
        SaleDate = sold.ToDateTime(TimeOnly.MinValue)
    };

    [Fact]
    public void Build_StillPricesAnAssetOnTheDaysItWasHeld()
    {
        // Bought on the 1st, sold on the 6th. The 5th must show it at market value.
        var sales = new[] { Sale("AAPL", 2m, 100m, 130m, D(2026, 1, 1), D(2026, 1, 6)) };
        var series = new Dictionary<string, SymbolSeries>
        {
            ["AAPL"] = Series("AAPL", "USD", (1, 5, 150m), (1, 6, 130m))
        };

        var points = PortfolioSeriesBuilder.Build(
            Array.Empty<PortfolioItem>(), sales, series, new[] { D(2026, 1, 5), D(2026, 1, 6) });

        Assert.Equal(300m, points[0].Value);  // still held: 2 * 150
        Assert.All(points, p => Assert.Equal(200m, p.Cost));
    }

    [Fact]
    public void Build_CountsProceedsAsCashAfterTheSale()
    {
        // Selling is not a loss. Once sold, the money is in hand and stops moving
        // with the market — otherwise the line would crater on the day of a sale.
        var sales = new[] { Sale("AAPL", 2m, 100m, 130m, D(2026, 1, 1), D(2026, 1, 6)) };
        var series = new Dictionary<string, SymbolSeries>
        {
            ["AAPL"] = Series("AAPL", "USD", (1, 5, 150m), (1, 6, 130m), (1, 7, 50m))
        };

        var points = PortfolioSeriesBuilder.Build(
            Array.Empty<PortfolioItem>(), sales, series,
            new[] { D(2026, 1, 6), D(2026, 1, 7) });

        Assert.Equal(260m, points[0].Value);  // proceeds: 2 * 130
        Assert.Equal(260m, points[1].Value);  // the crash afterwards is not ours
    }

    [Fact]
    public void Build_IgnoresASoldLotBeforeItWasBought()
    {
        var sales = new[] { Sale("AAPL", 2m, 100m, 130m, D(2026, 1, 5), D(2026, 1, 8)) };
        var series = new Dictionary<string, SymbolSeries>
        {
            ["AAPL"] = Series("AAPL", "USD", (1, 4, 150m), (1, 5, 150m))
        };

        var points = PortfolioSeriesBuilder.Build(
            Array.Empty<PortfolioItem>(), sales, series, new[] { D(2026, 1, 4), D(2026, 1, 5) });

        var only = Assert.Single(points);
        Assert.Equal(D(2026, 1, 5), only.Date);
        Assert.Equal(200m, only.Cost);
    }

    [Fact]
    public void Build_CombinesOpenPositionsAndClosedTrades()
    {
        var positions = new[] { Position("MSFT", 1m, 300m, D(2026, 1, 1)) };
        var sales = new[] { Sale("AAPL", 2m, 100m, 130m, D(2026, 1, 1), D(2026, 1, 6)) };
        var series = new Dictionary<string, SymbolSeries>
        {
            ["MSFT"] = Series("MSFT", "USD", (1, 6, 320m)),
            ["AAPL"] = Series("AAPL", "USD", (1, 6, 130m))
        };

        var point = Assert.Single(
            PortfolioSeriesBuilder.Build(positions, sales, series, new[] { D(2026, 1, 6) }));

        Assert.Equal(580m, point.Value);   // 320 held + 260 cash from the sale
        Assert.Equal(500m, point.Cost);    // 300 + 200
        Assert.Equal(80m, point.ProfitLoss);
    }

    [Fact]
    public void Build_KeepsCostBasisOfSoldLots()
    {
        // What was invested does not shrink because a position was closed; otherwise
        // the invested line would jump around as trades are made.
        var sales = new[] { Sale("AAPL", 2m, 100m, 130m, D(2026, 1, 1), D(2026, 1, 2)) };

        var points = PortfolioSeriesBuilder.Build(
            Array.Empty<PortfolioItem>(), sales, new Dictionary<string, SymbolSeries>(),
            new[] { D(2026, 1, 3), D(2026, 1, 4) });

        Assert.All(points, p => Assert.Equal(200m, p.Cost));
        Assert.All(points, p => Assert.Equal(260m, p.Value));
    }

    [Fact]
    public void HistoryPoint_ReportsProfitAndPercentage()
    {
        var point = new HistoryPoint(D(2026, 1, 5), Value: 120m, Cost: 100m);

        Assert.Equal(20m, point.ProfitLoss);
        Assert.Equal(20m, point.ProfitLossPercentage);
    }

    [Fact]
    public void HistoryPoint_PercentageIsZeroWhenNothingWasPaid()
    {
        Assert.Equal(0m, new HistoryPoint(D(2026, 1, 5), 120m, 0m).ProfitLossPercentage);
    }
}
