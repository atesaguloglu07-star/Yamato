using System;
using System.Linq;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for brokerage commission.
///
/// Left out, every profit figure in the app reads better than the money in the
/// account — and not by a rounding error: a 0.2% commission on a $3.57 position is
/// more than a day's movement. The awkward part is a partial sale, where the fee
/// paid to buy a lot has to follow the units that leave it, and come back with them
/// if the sale is undone.
/// </summary>
public class FeeTests
{
    private static PortfolioItem Lot(decimal quantity, decimal price, decimal fee) => new()
    {
        Symbol = "THYAO.IS",
        CompanyName = "Turkish Airlines",
        Quantity = quantity,
        AveragePrice = price,
        Fee = fee,
        PurchaseDate = DateTime.Now.AddDays(-30)
    };

    // --- What a position cost ----------------------------------------------

    [Fact]
    public void TheCommissionIsPartOfWhatThePositionCost()
    {
        var lot = Lot(100m, 5m, 2.50m);

        Assert.Equal(502.50m, lot.TotalCost);
        Assert.Equal(5.025m, lot.EffectiveUnitCost);
    }

    [Fact]
    public void ThePurchasePriceItselfIsLeftAlone()
    {
        // Folding the fee into the price would keep the totals right while corrupting
        // the one number the row exists to record — and it could never be checked
        // against a broker statement again.
        var lot = Lot(100m, 5m, 2.50m);

        Assert.Equal(5m, lot.AveragePrice);
        Assert.Equal("$ 5.00", lot.AveragePriceFormatted);
    }

    [Fact]
    public void APositionIsOnlyInProfitOnceTheCommissionIsCovered()
    {
        // Up 0.4% on price, but the fee was 0.5% of the position. The account is down.
        var lot = Lot(100m, 5m, 2.50m);
        lot.CurrentPrice = 5.02m;

        Assert.Equal(502m, lot.CurrentValue);
        Assert.True(lot.ProfitLoss < 0);
        Assert.Equal(-0.50m, lot.ProfitLoss);
    }

    [Fact]
    public void TheBreakEvenPriceIncludesTheCommission()
    {
        var lot = Lot(100m, 5m, 2.50m);
        lot.CurrentPrice = lot.EffectiveUnitCost;

        Assert.Equal(0m, lot.ProfitLoss);
    }

    [Fact]
    public void APositionWithNoFeeBehavesExactlyAsItDidBefore()
    {
        // Every position recorded before this existed has a fee of 0, and none of
        // their figures may move because the column was added.
        var lot = Lot(10m, 100m, 0m);
        lot.CurrentPrice = 110m;

        Assert.Equal(1000m, lot.TotalCost);
        Assert.Equal(100m, lot.ProfitLoss);
        Assert.Equal(10m, lot.ProfitLossPercentage);
    }

    [Fact]
    public void TheFeeIsSpelledOutInTheRowsOwnSummary()
    {
        var lot = Lot(100m, 5m, 2.50m);
        lot.CurrentPrice = 6m;

        Assert.Contains("$ 2.50 commission", lot.EarningsSentence);
        Assert.Contains("$ 502.50 all in", lot.EarningsSentence);
    }

    // --- Rolled up into a position -----------------------------------------

    [Fact]
    public void GroupTotalsCountTheCommissionOnEveryLot()
    {
        var group = new PositionGroup("THYAO.IS");

        var first = Lot(100m, 5m, 2.50m);
        first.CurrentPrice = 6m;
        var second = Lot(50m, 6m, 1.50m);
        second.CurrentPrice = 6m;

        group.Refresh(new[] { first, second });

        Assert.Equal(4m, group.Fees);
        Assert.Equal(804m, group.TotalCost);      // 500 + 2.50 + 300 + 1.50
        Assert.Equal(900m, group.CurrentValue);
        Assert.Equal(96m, group.ProfitLoss);
    }

    [Fact]
    public void TheAverageCostIsTheRealBreakEvenNotJustThePriceAverage()
    {
        var group = new PositionGroup("X");
        var lot = Lot(100m, 5m, 2.50m);
        lot.CurrentPrice = 6m;

        group.Refresh(new[] { lot });

        Assert.Equal(5.025m, group.AverageCost);
        Assert.Contains("fees in", group.AverageCostNote);
    }

    [Fact]
    public void ThePositionSummarySaysHowMuchOfTheCostWasCommission()
    {
        var group = new PositionGroup("X");
        var lot = Lot(100m, 5m, 2.50m);
        lot.CurrentPrice = 6m;

        group.Refresh(new[] { lot });

        Assert.Contains("You put in $ 502.50", group.EarningsSentence);
        Assert.Contains("$ 2.50 of that was commission", group.EarningsSentence);
    }

    [Fact]
    public void APositionWithNoCommissionDoesNotMentionOne()
    {
        var group = new PositionGroup("X");
        var lot = Lot(10m, 100m, 0m);
        lot.CurrentPrice = 110m;

        group.Refresh(new[] { lot });

        Assert.DoesNotContain("commission", group.EarningsSentence);
    }

    // --- Selling ------------------------------------------------------------

    [Fact]
    public void ASaleKeepsWhatWasActuallyReceivedAndWhatItActuallyCost()
    {
        var sale = new SaleItem
        {
            Quantity = 100m,
            BuyPrice = 5m,
            SellPrice = 8m,
            BuyFee = 2.50m,
            SellFee = 4m
        };

        Assert.Equal(502.50m, sale.CostBasis);
        Assert.Equal(796m, sale.Proceeds);
        Assert.Equal(293.50m, sale.RealizedProfitLoss);
        Assert.Equal(6.50m, sale.TotalFees);
    }

    [Fact]
    public void SellingPartOfALotTakesItsShareOfThePurchaseCommission()
    {
        using var workspace = new TempWorkspace();
        var database = new DatabaseService(workspace.Combine("portfolio.db"));
        database.InitializeDatabase();
        database.AddPortfolioItem(Lot(100m, 5m, 4m));

        var id = database.GetPortfolio().Single().Id;

        // A quarter of the lot carries a quarter of what it cost to buy.
        Assert.True(database.SellPortfolioItem(id, 25m, 8m, DateTime.Now, sellFee: 1m));

        var sale = database.GetSales().Single();
        Assert.Equal(1m, sale.BuyFee);
        Assert.Equal(1m, sale.SellFee);

        // And what stays behind keeps the rest — counting the whole fee twice would
        // overstate both the closed trade's loss and the open position's cost.
        var remaining = database.GetPortfolio().Single();
        Assert.Equal(75m, remaining.Quantity);
        Assert.Equal(3m, remaining.Fee);
    }

    [Fact]
    public void SellingTheWholeLotTakesTheWholeCommissionWithIt()
    {
        using var workspace = new TempWorkspace();
        var database = new DatabaseService(workspace.Combine("portfolio.db"));
        database.InitializeDatabase();
        database.AddPortfolioItem(Lot(100m, 5m, 4m));

        var id = database.GetPortfolio().Single().Id;
        Assert.True(database.SellPortfolioItem(id, 100m, 8m, DateTime.Now, sellFee: 3m));

        Assert.Empty(database.GetPortfolio());
        Assert.Equal(4m, database.GetSales().Single().BuyFee);
    }

    [Fact]
    public void UndoingAPartialSaleReturnsTheCommissionWithTheUnits()
    {
        // Returning the quantity alone would leave those units looking as though they
        // had cost nothing to buy.
        using var workspace = new TempWorkspace();
        var database = new DatabaseService(workspace.Combine("portfolio.db"));
        database.InitializeDatabase();
        database.AddPortfolioItem(Lot(100m, 5m, 4m));

        var id = database.GetPortfolio().Single().Id;
        database.SellPortfolioItem(id, 25m, 8m, DateTime.Now, sellFee: 1m);

        Assert.True(database.UndoSale(database.GetSales().Single().Id));

        var restored = database.GetPortfolio().Single();
        Assert.Equal(100m, restored.Quantity);
        Assert.Equal(4m, restored.Fee);
    }

    [Fact]
    public void UndoingASaleThatClosedThePositionRestoresItsCommissionToo()
    {
        using var workspace = new TempWorkspace();
        var database = new DatabaseService(workspace.Combine("portfolio.db"));
        database.InitializeDatabase();
        database.AddPortfolioItem(Lot(100m, 5m, 4m));

        var id = database.GetPortfolio().Single().Id;
        database.SellPortfolioItem(id, 100m, 8m, DateTime.Now, sellFee: 3m);
        database.UndoSale(database.GetSales().Single().Id);

        var restored = database.GetPortfolio().Single();
        Assert.Equal(100m, restored.Quantity);
        Assert.Equal(4m, restored.Fee);
    }

    [Fact]
    public void ANegativeSellingCommissionIsRefused()
    {
        using var workspace = new TempWorkspace();
        var database = new DatabaseService(workspace.Combine("portfolio.db"));
        database.InitializeDatabase();
        database.AddPortfolioItem(Lot(100m, 5m, 0m));

        var id = database.GetPortfolio().Single().Id;

        Assert.False(database.SellPortfolioItem(id, 10m, 8m, DateTime.Now, sellFee: -1m));
        Assert.Equal(100m, database.GetPortfolio().Single().Quantity);
    }

    // --- Everything downstream ----------------------------------------------

    [Fact]
    public void MoneyPaidInCountsTheCommissionThatLeftTheAccountWithIt()
    {
        var lot = Lot(100m, 5m, 2.50m);
        lot.CurrentPrice = 6m;

        var ledger = CashFlowLedger.Build(new[] { lot }, Array.Empty<SaleItem>());

        Assert.Equal(502.50m, ledger.TotalIn);
    }

    [Fact]
    public void EarningsByAssetAreReportedAfterFees()
    {
        var lot = Lot(100m, 5m, 2.50m);
        lot.CurrentPrice = 6m;

        var row = Assert.Single(AssetContribution.Build(new[] { lot }, Array.Empty<SaleItem>()));

        Assert.Equal(502.50m, row.OpenCost);
        Assert.Equal(97.50m, row.Total);
        Assert.Equal(2.50m, row.Fees);
        Assert.Contains("after 2.50 fees", row.SourceSummary);
    }

    [Fact]
    public void CategoryTotalsCountCommissionAsCost()
    {
        var lot = Lot(100m, 5m, 2.50m);
        lot.CurrentPrice = 6m;

        var row = Assert.Single(CategoryPerformance.Build(
            new[] { lot },
            new System.Collections.Generic.Dictionary<string, string> { ["THYAO.IS"] = "Turkish Stocks" }));

        Assert.Equal(502.50m, row.Cost);
        Assert.Equal(97.50m, row.ProfitLoss);
    }
}
