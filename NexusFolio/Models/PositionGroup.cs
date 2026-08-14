using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace NexusFolio.Models;

/// <summary>
/// Every purchase of one asset, seen as a single position.
///
/// Buying gold twice writes two rows, which is right — each purchase keeps its own
/// date and price, and that is the record worth having. But two rows alone never
/// answer "how much gold do I actually hold, and what did it cost me on average".
/// This is that answer, without collapsing the detail underneath it.
/// </summary>
public class PositionGroup : INotifyPropertyChanged
{
    public string Symbol { get; }

    public PositionGroup(string symbol)
    {
        Symbol = symbol;
    }

    public string Name { get; private set; } = string.Empty;
    public decimal TotalQuantity { get; private set; }
    public decimal TotalCost { get; private set; }
    public decimal CurrentValue { get; private set; }
    public decimal DividendIncome { get; private set; }
    public int LotCount { get; private set; }

    /// <summary>Earliest purchase across the lots — how long this holding has existed.</summary>
    public DateTime FirstPurchase { get; private set; } = DateTime.Now;

    /// <summary>
    /// Weighted average cost per unit. Not the average of the prices: buying 0.1 g at
    /// $143 and 0.25 g at $135 averages to $137.29, not $139.
    /// </summary>
    public decimal AverageCost => TotalQuantity > 0 ? TotalCost / TotalQuantity : 0m;

    public decimal ProfitLoss => (CurrentValue - TotalCost) + DividendIncome;
    public decimal ProfitLossPercentage => TotalCost > 0 ? ProfitLoss / TotalCost * 100 : 0m;

    public int HoldingDays => Math.Max(0, (DateTime.Now.Date - FirstPurchase.Date).Days);

    /// <summary>
    /// Return scaled to a year, so holdings of different ages can be compared.
    /// Under a week it is not reported: annualising two days of noise produces
    /// spectacular numbers that mean nothing.
    /// </summary>
    public decimal? AnnualizedReturn
    {
        get
        {
            if (HoldingDays < 7 || TotalCost <= 0) return null;
            return ProfitLossPercentage * 365m / HoldingDays;
        }
    }

    /// <summary>Recomputes the totals from the lots currently held.</summary>
    public void Refresh(IReadOnlyList<PortfolioItem> lots)
    {
        LotCount = lots.Count;
        Name = lots.FirstOrDefault()?.CompanyName ?? Symbol;
        TotalQuantity = lots.Sum(l => l.Quantity);
        TotalCost = lots.Sum(l => l.AveragePrice * l.Quantity);
        CurrentValue = lots.Sum(l => l.CurrentPrice * l.Quantity);
        DividendIncome = lots.Sum(l => l.DividendIncome);
        FirstPurchase = lots.Count > 0 ? lots.Min(l => l.PurchaseDate) : DateTime.Now;

        OnPropertyChanged(string.Empty); // every displayed value may have moved
    }

    // --- Display helpers ---------------------------------------------------

    public string QuantityFormatted => PriceFormat.Quantity(TotalQuantity);
    public string AverageCostFormatted => $"$ {PriceFormat.Money(AverageCost)}";
    public string CurrentValueFormatted => $"$ {CurrentValue:N2}";
    public string TotalCostFormatted => $"$ {TotalCost:N2}";

    public string ProfitLossFormatted => ProfitLoss >= 0
        ? $"+$ {ProfitLoss:N2}"
        : $"-$ {Math.Abs(ProfitLoss):N2}";

    public string ProfitLossPercentageFormatted => $"{ProfitLossPercentage:+0.00;-0.00;0.00}%";
    public string ProfitLossColor => ProfitLoss >= 0 ? "#10B981" : "#EF4444";

    public string LotSummary => LotCount == 1 ? "1 purchase" : $"{LotCount} purchases";

    public string HoldingSummary
    {
        get
        {
            var days = HoldingDays == 1 ? "1 day" : $"{HoldingDays} days";
            var annual = AnnualizedReturn;
            return annual.HasValue ? $"held {days} · {annual.Value:+0.0;-0.0;0.0}%/yr" : $"held {days}";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
