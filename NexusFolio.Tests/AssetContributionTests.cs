using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for "how much did this investment actually make me".
///
/// The portfolio table can only answer that for what is still held. Sell a holding
/// in full and it leaves the table, taking the record of what it made with it — so
/// the asset that produced the year's largest profit could be the one asset nothing
/// on screen mentions. These cover the arithmetic that keeps the answer true across
/// a sale, a dividend and a symbol the price service cannot value.
/// </summary>
public class AssetContributionTests
{
    private static PortfolioItem Lot(string symbol, decimal quantity, decimal cost, decimal current) => new()
    {
        Symbol = symbol,
        CompanyName = symbol switch { "BTC-USD" => "Bitcoin", _ => symbol },
        Quantity = quantity,
        AveragePrice = cost,
        CurrentPrice = current,
        PurchaseDate = DateTime.Now.AddDays(-30)
    };

    private static SaleItem Sale(string symbol, decimal quantity, decimal buy, decimal sell) => new()
    {
        Symbol = symbol,
        Quantity = quantity,
        BuyPrice = buy,
        SellPrice = sell,
        PurchaseDate = DateTime.Now.AddDays(-60),
        SaleDate = DateTime.Now.AddDays(-10)
    };

    private static List<AssetContribution> Build(
        IEnumerable<PortfolioItem>? positions = null,
        IEnumerable<SaleItem>? sales = null) =>
        AssetContribution.Build(
            (positions ?? Array.Empty<PortfolioItem>()).ToList(),
            (sales ?? Array.Empty<SaleItem>()).ToList());

    [Fact]
    public void GainStillOnPaperIsCounted()
    {
        var row = Assert.Single(Build(positions: new[] { Lot("BTC-USD", 1m, 100m, 150m) }));

        Assert.Equal(50m, row.Open);
        Assert.Equal(50m, row.Total);
        Assert.Equal(50m, row.TotalPercentage);
    }

    [Fact]
    public void ProfitBankedFromASaleIsCountedToo()
    {
        var row = Assert.Single(Build(sales: new[] { Sale("BTC-USD", 1m, 100m, 130m) }));

        Assert.Equal(30m, row.Realized);
        Assert.Equal(30m, row.Total);
    }

    [Fact]
    public void DividendsAreEarningsAsMuchAsAPriceMove()
    {
        var lot = Lot("KO", 10m, 10m, 10m);
        lot.DividendIncome = 4m;

        var row = Assert.Single(Build(positions: new[] { lot }));

        // The price went nowhere. The four dollars were still earned.
        Assert.Equal(0m, row.Open);
        Assert.Equal(4m, row.Total);
    }

    [Fact]
    public void AnAssetSoldOutEntirelyStillReportsWhatItMade()
    {
        // Nothing is held, so the portfolio table has no row for this at all — which
        // is exactly the case this list exists to cover.
        var row = Assert.Single(Build(sales: new[] { Sale("THYAO.IS", 100m, 5m, 8m) }));

        Assert.True(row.IsClosed);
        Assert.Equal(300m, row.Total);
        Assert.Equal("sold out", row.StatusNote);
    }

    [Fact]
    public void HeldAndSoldPartsOfOneAssetAddUpIntoASingleRow()
    {
        var row = Assert.Single(Build(
            positions: new[] { Lot("BTC-USD", 1m, 100m, 140m) },   // +40 on paper
            sales: new[] { Sale("BTC-USD", 1m, 100m, 130m) }));    // +30 banked

        Assert.Equal(40m, row.Open);
        Assert.Equal(30m, row.Realized);
        Assert.Equal(70m, row.Total);
    }

    [Fact]
    public void ThePercentageMeasuresAgainstEverythingPutIn()
    {
        // Selling removes the sold units' cost from the open position. Measuring the
        // combined profit against what is left would report 70 on 100 — as though the
        // second hundred dollars had never been spent.
        var row = Assert.Single(Build(
            positions: new[] { Lot("BTC-USD", 1m, 100m, 140m) },
            sales: new[] { Sale("BTC-USD", 1m, 100m, 130m) }));

        Assert.Equal(200m, row.TotalCost);
        Assert.Equal(35m, row.TotalPercentage);
    }

    [Fact]
    public void AnUnpricedLotIsLeftOutRatherThanCountedAsWorthless()
    {
        // CurrentPrice 0 means the price service carries nothing for this symbol.
        // Valuing it at zero would report the whole cost as a loss — a claim about
        // the market, when the only thing that happened is a missing feed.
        var row = Assert.Single(Build(positions: new[] { Lot("AFA", 100m, 2m, 0m) }));

        Assert.Equal(0m, row.Open);
        Assert.Equal(0m, row.Total);
        Assert.True(row.HasUnpriced);
        Assert.Equal(200m, row.UnpricedCost);
        Assert.Contains("unpriced", row.StatusNote);
    }

    [Fact]
    public void APartlyUnpricedAssetStillReportsWhatThePricedPartDid()
    {
        var row = Assert.Single(Build(positions: new[]
        {
            Lot("AFA", 100m, 2m, 3m),   // priced: +100
            Lot("AFA", 50m, 2m, 0m)     // not priced at all
        }));

        Assert.Equal(100m, row.Open);
        Assert.True(row.HasUnpriced);
    }

    [Fact]
    public void RowsAreOrderedBestFirstAndWorstLast()
    {
        var rows = Build(positions: new[]
        {
            Lot("FLAT", 1m, 100m, 100m),
            Lot("LOSER", 1m, 100m, 60m),
            Lot("WINNER", 1m, 100m, 180m)
        });

        Assert.Equal(new[] { "WINNER", "FLAT", "LOSER" }, rows.Select(r => r.Symbol));
    }

    [Fact]
    public void TheBarIsScaledToTheBiggestMoveInEitherDirection()
    {
        // A large loss has to draw as long as a large gain. Scaling to the winners
        // alone squashes every loss against the axis, which is the one direction a
        // reader most needs to see at full size.
        var rows = Build(positions: new[]
        {
            Lot("WINNER", 1m, 100m, 200m),  // +100
            Lot("LOSER", 1m, 100m, 0.0001m) // ~-100
        });

        var winner = rows.Single(r => r.Symbol == "WINNER");
        var loser = rows.Single(r => r.Symbol == "LOSER");

        Assert.Equal(AssetContribution.BarTrack, winner.BarWidth, 1);
        Assert.True(loser.BarWidth > AssetContribution.BarTrack * 0.99);
    }

    [Fact]
    public void TheSourceSummarySeparatesPaperProfitFromMoneyInHand()
    {
        var row = Assert.Single(Build(
            positions: new[] { Lot("BTC-USD", 1m, 100m, 140m) },
            sales: new[] { Sale("BTC-USD", 1m, 100m, 130m) }));

        // One number labelled "earned" hides the difference between a price that
        // could give it all back tomorrow and cash already banked.
        Assert.Contains("on paper", row.SourceSummary);
        Assert.Contains("banked", row.SourceSummary);
    }

    [Fact]
    public void SymbolsAreMatchedWithoutRegardToCase()
    {
        var rows = Build(
            positions: new[] { Lot("btc-usd", 1m, 100m, 140m) },
            sales: new[] { Sale("BTC-USD", 1m, 100m, 130m) });

        var row = Assert.Single(rows);
        Assert.Equal(70m, row.Total);
    }

    [Fact]
    public void NothingHeldAndNothingSoldProducesNoRows()
    {
        Assert.Empty(Build());
    }

    [Fact]
    public void AnAssetWithNoCostDoesNotDivideByZero()
    {
        var row = Assert.Single(Build(positions: new[] { Lot("FREE", 1m, 0m, 10m) }));

        Assert.Equal(0m, row.TotalPercentage);
        Assert.Equal("—", row.TotalPercentageFormatted);
    }
}
