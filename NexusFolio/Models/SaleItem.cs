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

    // --- Snapshot of the position at the moment of sale ---------------------
    //
    // These describe the lot the units came from, not the sale itself, and nothing
    // displays them. They are recorded because selling a position in full deletes
    // the Portfolio row that holds them, and undoing that sale has to put the row
    // back as it was rather than as a bare symbol and quantity.

    /// <summary>Dividend booked against the lot when it was sold. 0 for older sales.</summary>
    public decimal DividendIncome { get; set; }

    /// <summary>
    /// Whether the lot was hand-priced. Restoring this matters: a TEFAS fund that
    /// came back without the flag would be sent to the price service, which resolves
    /// some fund codes to unrelated listed companies.
    /// </summary>
    public bool IsManualPrice { get; set; }

    /// <summary>The hand-entered price at sale time, in USD.</summary>
    public decimal ManualPrice { get; set; }

    /// <summary>
    /// Why the position was bought, carried over from it.
    ///
    /// Worth more after a trade is finished than during it: a closed position is the
    /// only kind you can check the reasoning against an outcome for.
    /// </summary>
    public string Note { get; set; } = string.Empty;

    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    /// <summary>
    /// The share of the original purchase commission that belongs to these units, in USD.
    ///
    /// Apportioned rather than carried whole: selling a third of a lot takes a third
    /// of what it cost to buy it. Charging the entire purchase commission against the
    /// first partial sale would overstate that trade's loss and leave the units still
    /// held looking as though they were bought for nothing.
    /// </summary>
    public decimal BuyFee { get; set; }

    /// <summary>Commission paid to sell, in USD. Comes out of the proceeds.</summary>
    public decimal SellFee { get; set; }

    /// <summary>What the sale actually put in your hand, after the selling commission.</summary>
    public decimal Proceeds => (SellPrice * Quantity) - SellFee;

    /// <summary>What the sold units cost, including the commission paid to buy them.</summary>
    public decimal CostBasis => (BuyPrice * Quantity) + BuyFee;

    /// <summary>Both commissions together — what the round trip cost in fees alone.</summary>
    public decimal TotalFees => BuyFee + SellFee;

    public bool HasFees => TotalFees > 0;

    public string TotalFeesFormatted => $"$ {TotalFees:N2}";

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
