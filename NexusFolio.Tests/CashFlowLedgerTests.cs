using System;
using System.Linq;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

public class CashFlowLedgerTests
{
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    private static PortfolioItem Position(string symbol, decimal quantity, decimal cost, DateOnly purchased) => new()
    {
        Symbol = symbol,
        CompanyName = symbol,
        Quantity = quantity,
        AveragePrice = cost,
        PurchaseDate = purchased.ToDateTime(TimeOnly.MinValue)
    };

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
    public void Build_RecordsWhatThePortfolioWasOpenedWith()
    {
        var positions = new[]
        {
            Position("BTC-USD", 1m, 80m, D(2026, 8, 1)),
            Position("ETH-USD", 1m, 10m, D(2026, 8, 15))
        };

        var ledger = CashFlowLedger.Build(positions, Array.Empty<SaleItem>());

        Assert.Equal(D(2026, 8, 1), ledger.StartedOn);
        Assert.Equal(80m, ledger.StartedWith);
        Assert.Equal(1, ledger.TopUpCount);
        Assert.Equal(90m, ledger.TotalIn);
    }

    [Fact]
    public void Build_TreatsPurchasesOnOneDayAsASinglePayment()
    {
        // Three things bought the same afternoon is one time money went in, which is
        // how anyone would describe it.
        var positions = new[]
        {
            Position("BTC-USD", 1m, 20m, D(2026, 8, 14)),
            Position("ETH-USD", 1m, 11m, D(2026, 8, 14)),
            Position("SOL-USD", 1m, 5m, D(2026, 8, 14))
        };

        var ledger = CashFlowLedger.Build(positions, Array.Empty<SaleItem>());

        var flow = Assert.Single(ledger.Flows);
        Assert.Equal(36m, flow.Amount);
        Assert.True(flow.IsDeposit);
        Assert.Equal(0, ledger.TopUpCount);
    }

    [Fact]
    public void Build_CountsSaleProceedsAsMoneyTakenOut()
    {
        var sales = new[] { Sale("BTC-USD", 1m, 80m, 120m, D(2026, 8, 1), D(2026, 8, 10)) };

        var ledger = CashFlowLedger.Build(Array.Empty<PortfolioItem>(), sales);

        // The $80 went in when it was bought; the $120 came back out when it was sold.
        Assert.Equal(80m, ledger.TotalIn);
        Assert.Equal(120m, ledger.TotalOut);
        Assert.Equal(-40m, ledger.NetInvested);
    }

    [Fact]
    public void Build_KeepsMoneyPaidInForSomethingLaterSold()
    {
        // Dropping a sold lot's purchase would rewrite the record of what was paid in.
        var sales = new[] { Sale("BTC-USD", 1m, 80m, 120m, D(2026, 8, 1), D(2026, 8, 10)) };

        var ledger = CashFlowLedger.Build(Array.Empty<PortfolioItem>(), sales);

        Assert.Equal(D(2026, 8, 1), ledger.StartedOn);
        Assert.Equal(80m, ledger.StartedWith);
    }

    [Fact]
    public void Build_ListsFlowsNewestFirst()
    {
        var positions = new[]
        {
            Position("BTC-USD", 1m, 80m, D(2026, 8, 1)),
            Position("ETH-USD", 1m, 10m, D(2026, 8, 15))
        };
        var sales = new[] { Sale("SOL-USD", 1m, 5m, 7m, D(2026, 8, 2), D(2026, 8, 12)) };

        var ledger = CashFlowLedger.Build(positions, sales);

        Assert.Equal(
            new[] { D(2026, 8, 15), D(2026, 8, 12), D(2026, 8, 2), D(2026, 8, 1) },
            ledger.Flows.Select(f => f.Date));
    }

    [Fact]
    public void Build_ReportsAnEmptyPortfolioWithoutInventingAStartDate()
    {
        var ledger = CashFlowLedger.Build(Array.Empty<PortfolioItem>(), Array.Empty<SaleItem>());

        Assert.False(ledger.HasFlows);
        Assert.Null(ledger.StartedOn);
        Assert.Equal(0m, ledger.TotalIn);
        Assert.Equal("Nothing paid in yet", ledger.StartedSummary);
    }

    [Fact]
    public void CashFlow_KeepsDepositsOutOfTheProfitColours()
    {
        var deposit = new CashFlow(D(2026, 8, 1), 80m, IsDeposit: true);
        var withdrawal = new CashFlow(D(2026, 8, 10), 120m, IsDeposit: false);

        // Neither is green: money in is not a gain, money out is not a loss.
        Assert.Equal("#60A5FA", deposit.Color);
        Assert.Equal("#FBBF24", withdrawal.Color);
        Assert.Equal("+ $ 80.00", deposit.AmountFormatted);
        Assert.Equal("- $ 120.00", withdrawal.AmountFormatted);
    }
}
