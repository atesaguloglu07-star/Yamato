using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;

namespace NexusFolio.Services;

/// <summary>
/// Works out what has been paid into the portfolio and taken back out of it.
///
/// The app keeps no cash account, and it does not need one: buying something is
/// money going in, at what it cost, on the day it was bought; selling something is
/// money coming back out, at what it fetched. Both are already recorded, so the
/// ledger is derived rather than stored — which also means it can never drift out of
/// step with the positions it describes.
/// </summary>
public static class CashFlowLedger
{
    public static MoneyLedger Build(IReadOnlyList<PortfolioItem> positions, IReadOnlyList<SaleItem> sales)
    {
        // Several purchases on one day are one payment in, as far as anyone thinks
        // about it. Sold lots count too: the money went in when it was bought, and
        // deleting that history because it was later sold would misstate the total.
        // p.TotalCost and s.CostBasis both include the commission: the money that left
        // the account on the day of a purchase was the price plus the fee, and this
        // panel is about money moved, not about the value of what it bought.
        var deposits = positions
            .Select(p => (Date: DateOnly.FromDateTime(p.PurchaseDate), Amount: p.TotalCost))
            .Concat(sales.Select(s => (Date: DateOnly.FromDateTime(s.PurchaseDate), Amount: s.CostBasis)))
            .GroupBy(x => x.Date)
            .Select(g => new CashFlow(g.Key, g.Sum(x => x.Amount), IsDeposit: true))
            .ToList();

        var withdrawals = sales
            .GroupBy(s => DateOnly.FromDateTime(s.SaleDate))
            .Select(g => new CashFlow(g.Key, g.Sum(s => s.Proceeds), IsDeposit: false))
            .ToList();

        var flows = deposits
            .Concat(withdrawals)
            .OrderByDescending(f => f.Date)     // newest first, the way a statement reads
            .ThenByDescending(f => f.IsDeposit)
            .ToList();

        var first = deposits.OrderBy(d => d.Date).FirstOrDefault();

        return new MoneyLedger
        {
            Flows = flows,
            TotalIn = deposits.Sum(d => d.Amount),
            TotalOut = withdrawals.Sum(w => w.Amount),
            StartedOn = deposits.Count > 0 ? first.Date : null,
            StartedWith = deposits.Count > 0 ? first.Amount : 0m,
            TopUpCount = Math.Max(0, deposits.Count - 1)
        };
    }
}
