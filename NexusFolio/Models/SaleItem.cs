using System;

namespace NexusFolio.Models;

/// <summary>
/// A closed (or partly closed) position: what was sold, when, and for how much.
///
/// Selling used to mean deleting the row, which threw away the whole record — when
/// you sold, at what price, and what you actually made. A notebook that only knows
/// what you hold today cannot tell you how you have done, so sales are kept.
/// </summary>
public class SaleItem
{
    public int Id { get; set; }

    /// <summary>
    /// The portfolio row these units came from, so undoing a sale can return them to
    /// the exact lot. Matching on price instead is unreliable: Microsoft.Data.Sqlite
    /// binds decimals as TEXT, so <c>AveragePrice = @BuyPrice</c> compares TEXT to
    /// REAL and never matches — which silently created a duplicate row instead.
    /// 0 for sales recorded before this was tracked.
    /// </summary>
    public int PortfolioId { get; set; }

    public string Symbol { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;

    /// <summary>How many units were sold. May be less than the position held.</summary>
    public decimal Quantity { get; set; }

    /// <summary>Average cost per unit at the time of the sale, in USD.</summary>
    public decimal BuyPrice { get; set; }

    /// <summary>Sale price per unit, in USD.</summary>
    public decimal SellPrice { get; set; }

    public DateTime PurchaseDate { get; set; }
    public DateTime SaleDate { get; set; }

    /// <summary>What the sale brought in, in USD.</summary>
    public decimal Proceeds => SellPrice * Quantity;

    /// <summary>What the sold units originally cost, in USD.</summary>
    public decimal CostBasis => BuyPrice * Quantity;

    /// <summary>Profit actually banked — unlike an open position, this no longer moves.</summary>
    public decimal RealizedProfitLoss => Proceeds - CostBasis;

    public decimal RealizedProfitLossPercentage =>
        CostBasis > 0 ? RealizedProfitLoss / CostBasis * 100 : 0;

    /// <summary>How long the position was held.</summary>
    public int HoldingDays => Math.Max(0, (SaleDate.Date - PurchaseDate.Date).Days);

    // --- Display helpers ---------------------------------------------------

    public string QuantityFormatted => PriceFormat.Quantity(Quantity);
    public string BuyPriceFormatted => $"$ {PriceFormat.Money(BuyPrice)}";
    public string SellPriceFormatted => $"$ {PriceFormat.Money(SellPrice)}";
    public string ProceedsFormatted => $"$ {Proceeds:N2}";

    public string RealizedProfitLossFormatted => RealizedProfitLoss >= 0
        ? $"+$ {RealizedProfitLoss:N2}"
        : $"-$ {Math.Abs(RealizedProfitLoss):N2}";

    public string RealizedProfitLossPercentageFormatted =>
        $"{RealizedProfitLossPercentage:+0.00;-0.00;0.00}%";

    public string RealizedColor => RealizedProfitLoss >= 0 ? "#10B981" : "#EF4444";
    public string HoldingLabel => HoldingDays == 1 ? "1 day" : $"{HoldingDays} days";
}
