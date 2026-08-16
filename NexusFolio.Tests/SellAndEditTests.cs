using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for selling and editing positions.
///
/// Selling used to mean deleting the row, which threw the trade away entirely. Now
/// it has to do two things together — record the sale and reduce the holding — and
/// getting only one of them right would leave the portfolio quietly wrong. That is
/// what most of these tests are guarding.
/// </summary>
public class SellAndEditTests
{
    private static DatabaseService NewService(TempWorkspace workspace)
    {
        var service = new DatabaseService(Path.Combine(workspace.Root, "portfolio.db"));
        service.InitializeDatabase();
        return service;
    }

    private static PortfolioItem Position(string symbol, decimal quantity, decimal price) => new()
    {
        Symbol = symbol,
        CompanyName = symbol,
        Quantity = quantity,
        AveragePrice = price,
        PurchaseDate = new DateTime(2026, 1, 10)
    };

    private static readonly DateTime SoldOn = new(2026, 2, 20);

    // --- Selling -----------------------------------------------------------

    [Fact]
    public void SellingEverythingClosesThePositionAndKeepsTheTrade()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 10m, 100m));

        var item = Assert.Single(service.GetPortfolio());
        Assert.True(service.SellPortfolioItem(item.Id, 10m, 120m, SoldOn));

        // Gone from the portfolio...
        Assert.Empty(service.GetPortfolio());

        // ...but not lost.
        var sale = Assert.Single(service.GetSales());
        Assert.Equal("AAPL", sale.Symbol);
        Assert.Equal(10m, sale.Quantity);
        Assert.Equal(100m, sale.BuyPrice);
        Assert.Equal(120m, sale.SellPrice);
        Assert.Equal(200m, sale.RealizedProfitLoss);
        Assert.Equal(20m, sale.RealizedProfitLossPercentage);
    }

    [Fact]
    public void SellingPartOfAPositionLeavesTheRest()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 10m, 100m));

        var item = Assert.Single(service.GetPortfolio());
        Assert.True(service.SellPortfolioItem(item.Id, 4m, 130m, SoldOn));

        var remaining = Assert.Single(service.GetPortfolio());
        Assert.Equal(6m, remaining.Quantity);
        Assert.Equal(100m, remaining.AveragePrice); // cost basis is unchanged by a sale

        var sale = Assert.Single(service.GetSales());
        Assert.Equal(4m, sale.Quantity);
        Assert.Equal(120m, sale.RealizedProfitLoss); // (130 - 100) * 4
    }

    [Fact]
    public void SellingAFractionalQuantityWorks()
    {
        // The whole point of decimal quantities: selling 0.05 of 0.10 g of gold.
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("XAU-GRAM", 0.10m, 143.85m));

        var item = Assert.Single(service.GetPortfolio());
        Assert.True(service.SellPortfolioItem(item.Id, 0.05m, 150m, SoldOn));

        Assert.Equal(0.05m, Assert.Single(service.GetPortfolio()).Quantity);
        Assert.Equal(0.3075m, Assert.Single(service.GetSales()).RealizedProfitLoss); // (150 - 143.85) * 0.05
    }

    [Fact]
    public void SellingAtALossIsRecordedAsALoss()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 5m, 200m));

        var item = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(item.Id, 5m, 180m, SoldOn);

        var sale = Assert.Single(service.GetSales());
        Assert.Equal(-100m, sale.RealizedProfitLoss);
        Assert.Equal(-10m, sale.RealizedProfitLossPercentage);
        Assert.Equal("#EF4444", sale.RealizedColor);
    }

    [Fact]
    public void SellingMoreThanIsHeldIsRefusedAndChangesNothing()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 10m, 100m));

        var item = Assert.Single(service.GetPortfolio());
        Assert.False(service.SellPortfolioItem(item.Id, 11m, 120m, SoldOn));

        Assert.Equal(10m, Assert.Single(service.GetPortfolio()).Quantity);
        Assert.Empty(service.GetSales());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void SellingAnInvalidQuantityIsRefused(int quantity)
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 10m, 100m));

        var item = Assert.Single(service.GetPortfolio());
        Assert.False(service.SellPortfolioItem(item.Id, quantity, 120m, SoldOn));
        Assert.Empty(service.GetSales());
    }

    [Fact]
    public void SellingAPositionThatIsGoneIsRefused()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        Assert.False(service.SellPortfolioItem(999, 1m, 100m, SoldOn));
        Assert.Empty(service.GetSales());
    }

    [Fact]
    public void SellingTwiceRecordsBothTrades()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 10m, 100m));

        var item = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(item.Id, 3m, 110m, SoldOn);
        service.SellPortfolioItem(item.Id, 2m, 130m, SoldOn.AddDays(5));

        Assert.Equal(5m, Assert.Single(service.GetPortfolio()).Quantity);

        var sales = service.GetSales();
        Assert.Equal(2, sales.Count);
        Assert.Equal(90m, sales.Sum(s => s.RealizedProfitLoss)); // 3*10 + 2*30
    }

    [Fact]
    public void ASaleRemembersWhenItWasBoughtAndSold()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 1m, 100m));

        var item = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(item.Id, 1m, 120m, SoldOn);

        var sale = Assert.Single(service.GetSales());
        Assert.Equal(new DateTime(2026, 1, 10), sale.PurchaseDate);
        Assert.Equal(SoldOn, sale.SaleDate);
        Assert.Equal(41, sale.HoldingDays); // 10 Jan -> 20 Feb
        Assert.Equal("41 days", sale.HoldingLabel);
    }

    // --- Undoing a sale ----------------------------------------------------
    //
    // Deleting the record alone would be worse than useless: the units would stay
    // gone and the portfolio would understate what is held. Undo has to reverse both.

    [Fact]
    public void UndoingAPartialSaleReturnsTheUnits()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 10m, 100m));

        var item = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(item.Id, 4m, 130m, SoldOn);
        Assert.Equal(6m, Assert.Single(service.GetPortfolio()).Quantity);

        var sale = Assert.Single(service.GetSales());
        Assert.True(service.UndoSale(sale.Id));

        Assert.Equal(10m, Assert.Single(service.GetPortfolio()).Quantity);
        Assert.Empty(service.GetSales());
    }

    [Fact]
    public void UndoingAFullSaleRecreatesTheClosedPosition()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 10m, 100m));

        var item = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(item.Id, 10m, 130m, SoldOn);
        Assert.Empty(service.GetPortfolio());

        var sale = Assert.Single(service.GetSales());
        Assert.True(service.UndoSale(sale.Id));

        var restored = Assert.Single(service.GetPortfolio());
        Assert.Equal("AAPL", restored.Symbol);
        Assert.Equal(10m, restored.Quantity);
        Assert.Equal(100m, restored.AveragePrice);
        Assert.Equal(new DateTime(2026, 1, 10), restored.PurchaseDate);
        Assert.Empty(service.GetSales());
    }

    [Fact]
    public void UndoReturnsUnitsToTheSameRowRatherThanCreatingANewOne()
    {
        // A real bug: the lot was matched on price, but decimals bind as TEXT while
        // the column is REAL, so the comparison never matched and undo silently
        // created a second row for the same asset.
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("XAG-GRAM", 3.96m, 2.167916470379521m));

        var item = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(item.Id, 1m, 2.09m, SoldOn);
        service.UndoSale(Assert.Single(service.GetSales()).Id);

        var restored = Assert.Single(service.GetPortfolio()); // exactly one row
        Assert.Equal(item.Id, restored.Id);
        Assert.Equal(3.96m, restored.Quantity);
    }

    [Fact]
    public void ASaleRemembersWhichLotItCameFrom()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 10m, 100m));

        var item = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(item.Id, 4m, 130m, SoldOn);

        Assert.Equal(item.Id, Assert.Single(service.GetSales()).PortfolioId);
    }

    [Fact]
    public void UndoingOneSaleLeavesTheOtherAlone()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 10m, 100m));

        var item = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(item.Id, 3m, 110m, SoldOn);
        service.SellPortfolioItem(item.Id, 2m, 120m, SoldOn);

        var first = service.GetSales().Last(); // oldest
        Assert.True(service.UndoSale(first.Id));

        Assert.Equal(8m, Assert.Single(service.GetPortfolio()).Quantity); // 5 + 3 back
        Assert.Single(service.GetSales());
    }

    [Fact]
    public void UndoingAFullSaleKeepsTheHandPricedFlag()
    {
        // The restored row used to come back with IsManualPrice = 0, which quietly
        // turned a TEFAS fund into a live-priced asset. From then on its code was sent
        // to the price service — and some fund codes resolve to unrelated listed
        // companies, so the position would show a real price for the wrong instrument.
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        var fund = Position("TTE", 100m, 12.40m);
        fund.IsManualPrice = true;
        fund.ManualPrice = 13.10m;
        service.AddPortfolioItem(fund);

        var item = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(item.Id, 100m, 13.50m, SoldOn);
        Assert.Empty(service.GetPortfolio());

        service.UndoSale(Assert.Single(service.GetSales()).Id);

        var restored = Assert.Single(service.GetPortfolio());
        Assert.True(restored.IsManualPrice);
        Assert.Equal(13.10m, restored.ManualPrice);
    }

    [Fact]
    public void UndoingAFullSaleKeepsTheDividendAlreadyBooked()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        var stock = Position("THYAO.IS", 50m, 8m);
        stock.DividendIncome = 42.50m;
        service.AddPortfolioItem(stock);

        var item = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(item.Id, 50m, 9m, SoldOn);
        service.UndoSale(Assert.Single(service.GetSales()).Id);

        Assert.Equal(42.50m, Assert.Single(service.GetPortfolio()).DividendIncome);
    }

    [Fact]
    public void UndoingAPartialSaleDoesNotDisturbTheSurvivingRow()
    {
        // The row is still there, so undo only adds units back to it. Its own flags
        // are the live ones and must not be overwritten by the sale's snapshot.
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        var fund = Position("AFA", 200m, 5m);
        fund.IsManualPrice = true;
        fund.ManualPrice = 5.40m;
        fund.DividendIncome = 10m;
        service.AddPortfolioItem(fund);

        var item = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(item.Id, 80m, 6m, SoldOn);
        service.UndoSale(Assert.Single(service.GetSales()).Id);

        var restored = Assert.Single(service.GetPortfolio());
        Assert.Equal(item.Id, restored.Id);
        Assert.Equal(200m, restored.Quantity);
        Assert.True(restored.IsManualPrice);
        Assert.Equal(5.40m, restored.ManualPrice);
        Assert.Equal(10m, restored.DividendIncome);
    }

    [Fact]
    public void UndoingASaleThatIsGoneIsRefused()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        Assert.False(service.UndoSale(999));
    }

    [Fact]
    public void UndoRestoresTheExactAmountRealized()
    {
        // Sell, undo, sell again the same way: the books must land where they started.
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("XAU-GRAM", 0.10m, 143.85m));

        var item = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(item.Id, 0.04m, 150m, SoldOn);
        var before = Assert.Single(service.GetSales()).RealizedProfitLoss;

        service.UndoSale(Assert.Single(service.GetSales()).Id);
        Assert.Equal(0.10m, Assert.Single(service.GetPortfolio()).Quantity);

        var again = Assert.Single(service.GetPortfolio());
        service.SellPortfolioItem(again.Id, 0.04m, 150m, SoldOn);

        Assert.Equal(before, Assert.Single(service.GetSales()).RealizedProfitLoss);
    }

    // --- Sale arithmetic ---------------------------------------------------

    [Fact]
    public void SaleReportsProceedsAndCostBasis()
    {
        var sale = new SaleItem { Quantity = 4m, BuyPrice = 25m, SellPrice = 30m };

        Assert.Equal(120m, sale.Proceeds);
        Assert.Equal(100m, sale.CostBasis);
        Assert.Equal(20m, sale.RealizedProfitLoss);
    }

    [Fact]
    public void SalePercentageIsZeroWhenNothingWasPaid()
    {
        var sale = new SaleItem { Quantity = 1m, BuyPrice = 0m, SellPrice = 10m };

        Assert.Equal(0m, sale.RealizedProfitLossPercentage);
    }

    [Fact]
    public void HoldingDaysIsNeverNegative()
    {
        // A sale date recorded before the purchase date is a typo, not a time machine.
        var sale = new SaleItem
        {
            PurchaseDate = new DateTime(2026, 3, 1),
            SaleDate = new DateTime(2026, 2, 1)
        };

        Assert.Equal(0, sale.HoldingDays);
    }

    // --- Editing -----------------------------------------------------------

    [Fact]
    public void EditingAPositionUpdatesEveryFieldExceptTheSymbol()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 10m, 100m));

        var item = Assert.Single(service.GetPortfolio());

        item.CompanyName = "Apple Inc.";
        item.Quantity = 12.5m;
        item.AveragePrice = 95.25m;
        item.PurchaseDate = new DateTime(2025, 6, 1);
        item.DividendIncome = 8m;
        service.UpdatePortfolioItem(item);

        var updated = Assert.Single(service.GetPortfolio());
        Assert.Equal("AAPL", updated.Symbol);
        Assert.Equal("Apple Inc.", updated.CompanyName);
        Assert.Equal(12.5m, updated.Quantity);
        Assert.Equal(95.25m, updated.AveragePrice);
        Assert.Equal(new DateTime(2025, 6, 1), updated.PurchaseDate);
        Assert.Equal(8m, updated.DividendIncome);
    }

    [Fact]
    public void EditingKeepsTheRowIdSoHistoryIsNotLost()
    {
        // Deleting and re-adding was the old workaround; it changed the id and threw
        // away the purchase date the performance chart is rebuilt from.
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 10m, 100m));

        var item = Assert.Single(service.GetPortfolio());
        var originalId = item.Id;

        item.Quantity = 20m;
        service.UpdatePortfolioItem(item);

        Assert.Equal(originalId, Assert.Single(service.GetPortfolio()).Id);
    }

    [Fact]
    public void EditingAHandPricedPositionKeepsItHandPriced()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        var position = Position("AFA", 100m, 0.40m);
        position.IsManualPrice = true;
        position.ManualPrice = 0.52m;
        service.AddPortfolioItem(position);

        var item = Assert.Single(service.GetPortfolio());
        item.ManualPrice = 0.61m;
        service.UpdatePortfolioItem(item);

        var updated = Assert.Single(service.GetPortfolio());
        Assert.True(updated.IsManualPrice);
        Assert.Equal(0.61m, updated.ManualPrice);
    }

    // --- Change notification -----------------------------------------------
    //
    // These exist because of a real bug: selling 2 of 3.96 grams updated the database
    // correctly but the table kept showing 3.96 until the app restarted. Quantity was
    // a plain auto-property, so the grid was never told it had changed. The data layer
    // tests all passed — only running the app revealed it.

    [Fact]
    public void ChangingQuantityNotifiesTheView()
    {
        var item = Position("AAPL", 10m, 100m);
        var changed = new List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        item.Quantity = 6m;

        Assert.Contains(nameof(PortfolioItem.Quantity), changed);
        Assert.Contains(nameof(PortfolioItem.QuantityFormatted), changed);
        Assert.Contains(nameof(PortfolioItem.ProfitLoss), changed);
        Assert.Contains(nameof(PortfolioItem.ProfitLossFormatted), changed);
        Assert.Contains(nameof(PortfolioItem.TotalCost), changed);
    }

    [Fact]
    public void ChangingPurchasePriceNotifiesTheView()
    {
        var item = Position("AAPL", 10m, 100m);
        var changed = new List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        item.AveragePrice = 90m;

        Assert.Contains(nameof(PortfolioItem.AveragePrice), changed);
        Assert.Contains(nameof(PortfolioItem.AveragePriceFormatted), changed);
        Assert.Contains(nameof(PortfolioItem.ProfitLoss), changed);
    }

    [Fact]
    public void ChangingNameDateAndDividendNotifyTheView()
    {
        var item = Position("AAPL", 10m, 100m);
        var changed = new List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        item.CompanyName = "Apple Inc.";
        item.PurchaseDate = new DateTime(2025, 5, 5);
        item.DividendIncome = 12m;

        Assert.Contains(nameof(PortfolioItem.CompanyName), changed);
        Assert.Contains(nameof(PortfolioItem.PurchaseDate), changed);
        Assert.Contains(nameof(PortfolioItem.DividendIncome), changed);
        Assert.Contains(nameof(PortfolioItem.ProfitLoss), changed);
    }

    [Fact]
    public void ChangingThePurchaseDateRedrawsHowLongItHasBeenHeld()
    {
        // "Held 210 days · +14.2%/yr" is computed from the date, not stored. Correcting
        // a mistyped purchase date has to redraw that column too, or the row shows a new
        // date next to a holding period measured from the old one.
        var item = Position("AAPL", 10m, 100m);
        var changed = new List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        item.PurchaseDate = new DateTime(2025, 5, 5);

        Assert.Contains(nameof(PortfolioItem.HoldingDays), changed);
        Assert.Contains(nameof(PortfolioItem.HoldingLabel), changed);
        Assert.Contains(nameof(PortfolioItem.AnnualizedReturn), changed);
        Assert.Contains(nameof(PortfolioItem.AnnualizedLabel), changed);
    }

    [Fact]
    public void TogglingTheHandPricedFlagRedrawsItsLabel()
    {
        var item = Position("AFA", 100m, 5m);
        var changed = new List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        item.IsManualPrice = true;

        Assert.Contains(nameof(PortfolioItem.IsManualPrice), changed);
        Assert.Contains(nameof(PortfolioItem.PriceSourceLabel), changed);
        Assert.Equal("manual", item.PriceSourceLabel);
    }

    [Fact]
    public void SettingTheSameValueDoesNotNotify()
    {
        var item = Position("AAPL", 10m, 100m);
        var changed = new List<string>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        item.Quantity = 10m;
        item.AveragePrice = 100m;

        Assert.Empty(changed);
    }

    [Fact]
    public void EditingOneRowLeavesTheOthersAlone()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);
        service.AddPortfolioItem(Position("AAPL", 10m, 100m));
        service.AddPortfolioItem(Position("MSFT", 5m, 300m));

        var apple = service.GetPortfolio().First(x => x.Symbol == "AAPL");
        apple.Quantity = 99m;
        service.UpdatePortfolioItem(apple);

        var microsoft = service.GetPortfolio().Single(x => x.Symbol == "MSFT");
        Assert.Equal(5m, microsoft.Quantity);
        Assert.Equal(300m, microsoft.AveragePrice);
    }
}
