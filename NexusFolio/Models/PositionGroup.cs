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

    /// <summary>Commission paid to open the lots still held, in USD.</summary>
    public decimal Fees { get; private set; }

    public bool HasFees => Fees > 0;

    /// <summary>
    /// How far behind this asset's price is, in minutes.
    ///
    /// Shown on the summary row, not only on the purchases underneath it: those are
    /// collapsed by default, and someone comparing this screen against a broker's is
    /// looking at the summary. A Borsa Istanbul price arrives around half an hour
    /// late, which is enough to make the two disagree and the app look wrong.
    /// </summary>
    public int PriceDelayMinutes { get; private set; }

    public bool IsPriceDelayed => HasPrice && PriceDelayMinutes >= PortfolioItem.DelayWorthMentioning;

    public string PriceDelayNote => IsPriceDelayed
        ? PriceDelayMinutes >= 60
            ? $"⏱ {PriceDelayMinutes / 60}h {PriceDelayMinutes % 60}m late"
            : $"⏱ {PriceDelayMinutes} min late"
        : string.Empty;

    /// <summary>Earliest purchase across the lots — how long this holding has existed.</summary>
    public DateTime FirstPurchase { get; private set; } = DateTime.Now;

    /// <summary>
    /// Weighted average cost per unit. Not the average of the prices: buying 0.1 g at
    /// $143 and 0.25 g at $135 averages to $137.29, not $139.
    ///
    /// Taken from everything held, including lots with no current price. What was
    /// paid is known whether or not the asset can be valued today — reading it off
    /// <see cref="TotalCost"/>, which covers priced lots only, reported "$ 0.00
    /// average cost" for a holding that plainly cost money.
    /// </summary>
    public decimal AverageCost => TotalQuantity > 0 ? TotalPaid / TotalQuantity : 0m;

    /// <summary>What every lot cost, priced or not.</summary>
    public decimal TotalPaid => TotalCost + UnpricedCost;

    public decimal ProfitLoss => (CurrentValue - TotalCost) + DividendIncome;
    public decimal ProfitLossPercentage => TotalCost > 0 ? ProfitLoss / TotalCost * 100 : 0m;

    /// <summary>What the priced lots were worth at yesterday's close.</summary>
    public decimal PreviousValue { get; private set; }

    /// <summary>
    /// Whether any lot has a previous close to compare against.
    ///
    /// Needed separately from <see cref="PreviousValue"/> being non-zero, because
    /// lots without one fall back to their current price — so a hand-priced holding,
    /// which never has a previous close, would otherwise produce a previous value
    /// equal to its current one and report a confident "today +$ 0.00". Its own row
    /// in the table says "—", and the two have to agree.
    /// </summary>
    private bool _anyPreviousClose;

    /// <summary>Today's move on this asset, in money. 0 when no previous close is known.</summary>
    public decimal DailyChange => HasDailyChange ? CurrentValue - PreviousValue : 0m;

    public decimal DailyChangePercentage => HasDailyChange ? DailyChange / PreviousValue * 100 : 0m;

    public bool HasDailyChange => _anyPreviousClose && PreviousValue > 0;

    /// <summary>
    /// Profit already banked on this asset, from the sales list. Kept separate from
    /// <see cref="ProfitLoss"/> on purpose: one figure still moves with the market
    /// and the other never will again.
    /// </summary>
    public decimal RealizedProfit { get; private set; }

    public int SaleCount { get; private set; }

    public bool HasRealized => SaleCount > 0;

    /// <summary>Everything this asset has produced: still on paper, banked, and paid out.</summary>
    public decimal TotalEarned => ProfitLoss + RealizedProfit;

    /// <summary>How much of the portfolio's current value sits in this asset, as a percentage.</summary>
    public double PortfolioShare { get; private set; }

    /// <summary>Catalog category ("Crypto", "BIST"), shown as a chip on the summary row.</summary>
    public string Category { get; set; } = string.Empty;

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

    /// <summary>How many of the lots the price service could not value.</summary>
    public int UnpricedLotCount { get; private set; }

    /// <summary>Every lot in this position is missing a price.</summary>
    public bool HasPrice => UnpricedLotCount < LotCount;

    /// <summary>Shows the "needs a price" marker on the position's summary row.</summary>
    public bool NeedsManualPrice => UnpricedLotCount > 0;

    /// <summary>
    /// How many lots carry a price typed in by hand rather than fetched.
    ///
    /// These are the other half of "no price feed carries this asset". The service
    /// cannot value a TEFAS fund either — the difference is only that somebody has
    /// already supplied a figure, so nothing is missing from the totals. Worth
    /// saying all the same: the number on the row is as old as the last time it was
    /// typed, and it is the one figure on the screen that does not move by itself.
    /// </summary>
    public int HandPricedLotCount { get; private set; }

    public bool IsHandPriced => HandPricedLotCount > 0;

    public string HandPricedNote => HandPricedLotCount == LotCount
        ? "Priced by hand — no feed carries this asset, so this figure is the one you entered and does not move on its own."
        : $"{HandPricedLotCount} of {LotCount} purchases are priced by hand; the rest are live.";

    /// <summary>Recomputes the totals from the lots currently held.</summary>
    /// <param name="lots">Every open purchase of this asset.</param>
    /// <param name="realizedProfit">Profit already banked on this asset, from closed trades.</param>
    /// <param name="saleCount">How many closed trades that came from.</param>
    /// <param name="portfolioValue">
    /// The whole portfolio's current value, so the position can state its own share of
    /// it. 0 leaves the share at zero rather than dividing by nothing.
    /// </param>
    public void Refresh(
        IReadOnlyList<PortfolioItem> lots,
        decimal realizedProfit = 0m,
        int saleCount = 0,
        decimal portfolioValue = 0m)
    {
        LotCount = lots.Count;
        Name = lots.FirstOrDefault()?.CompanyName ?? Symbol;
        TotalQuantity = lots.Sum(l => l.Quantity);
        DividendIncome = lots.Sum(l => l.DividendIncome);
        FirstPurchase = lots.Count > 0 ? lots.Min(l => l.PurchaseDate) : DateTime.Now;

        // Cost and value are taken from the lots that actually have a price.
        // Including an unpriced lot's cost against its value of zero reported a
        // total loss on a holding whose price simply had not been found — the
        // position looked wiped out rather than unknown.
        var priced = lots.Where(l => l.HasPrice).ToList();
        UnpricedLotCount = lots.Count - priced.Count;
        HandPricedLotCount = lots.Count(l => l.IsManualPrice);

        // l.TotalCost, not price × quantity: the commission paid to open the lot is
        // part of what it cost, and every profit figure below is measured against this.
        TotalCost = priced.Sum(l => l.TotalCost);
        CurrentValue = priced.Sum(l => l.CurrentPrice * l.Quantity);
        Fees = lots.Sum(l => l.Fee);

        // A lot without a previous close falls back to its current price, which keeps
        // both sides of the comparison over the same holdings — today's move is not
        // inflated by a lot nobody measured. When no lot has one at all there is
        // nothing to compare, and _anyPreviousClose is what says so.
        PreviousValue = priced.Sum(l => (l.PreviousClose > 0 ? l.PreviousClose : l.CurrentPrice) * l.Quantity);
        _anyPreviousClose = priced.Any(l => l.PreviousClose > 0);

        // What was paid for everything held, priced or not. The summary row shows
        // this so an unpriced lot is not simply invisible.
        UnpricedCost = lots.Where(l => !l.HasPrice).Sum(l => l.TotalCost);

        // The stalest of the priced lots. Hand-priced ones are excluded — they have no
        // feed to be behind, and their own marker already says they were typed in.
        PriceDelayMinutes = priced
            .Where(l => !l.IsManualPrice)
            .Select(l => l.PriceDelayMinutes)
            .DefaultIfEmpty(0)
            .Max();

        RealizedProfit = realizedProfit;
        SaleCount = saleCount;
        PortfolioShare = portfolioValue > 0 ? (double)(CurrentValue / portfolioValue) * 100 : 0;

        OnPropertyChanged(string.Empty); // every displayed value may have moved
    }

    /// <summary>What the unpriced lots cost, so the money is still accounted for.</summary>
    public decimal UnpricedCost { get; private set; }

    // --- Display helpers ---------------------------------------------------

    public string QuantityFormatted => PriceFormat.Quantity(TotalQuantity);
    public string AverageCostFormatted => $"$ {PriceFormat.Money(AverageCost)}";
    public string CurrentValueFormatted => HasPrice ? $"$ {CurrentValue:N2}" : "—";
    public string TotalCostFormatted => $"$ {TotalCost:N2}";

    /// <summary>What every lot of this asset cost, priced or not — the money actually put in.</summary>
    public string InvestedFormatted => $"$ {TotalPaid:N2}";

    public string ProfitLossFormatted => !HasPrice
        ? "—"
        : ProfitLoss >= 0
            ? $"+$ {ProfitLoss:N2}"
            : $"-$ {Math.Abs(ProfitLoss):N2}";

    public string ProfitLossPercentageFormatted =>
        HasPrice ? $"{ProfitLossPercentage:+0.00;-0.00;0.00}%" : string.Empty;

    public string ProfitLossColor => !HasPrice ? "#94A3B8" : ProfitLoss >= 0 ? "#10B981" : "#EF4444";

    /// <summary>Direction as a shape, so the figure does not rely on colour alone.</summary>
    public string ProfitArrow => !HasPrice ? string.Empty : ProfitLoss >= 0 ? "▲" : "▼";

    // --- Today ---------------------------------------------------------------

    public string DailyChangeFormatted => !HasDailyChange
        ? "—"
        : DailyChange >= 0 ? $"+$ {DailyChange:N2}" : $"-$ {Math.Abs(DailyChange):N2}";

    public string DailyChangePercentageFormatted =>
        HasDailyChange ? $"{DailyChangePercentage:+0.00;-0.00;0.00}%" : string.Empty;

    public string DailyChangeColor =>
        !HasDailyChange ? "#94A3B8" : DailyChange >= 0 ? "#34D399" : "#F87171";

    public string DailyChangeArrow =>
        !HasDailyChange ? string.Empty : DailyChange >= 0 ? "▲" : "▼";

    // --- Banked and collected -------------------------------------------------

    public string RealizedFormatted => RealizedProfit >= 0
        ? $"+$ {RealizedProfit:N2}"
        : $"-$ {Math.Abs(RealizedProfit):N2}";

    public string RealizedColor => RealizedProfit >= 0 ? "#10B981" : "#EF4444";

    public string RealizedNote => SaleCount switch
    {
        0 => "nothing sold yet",
        1 => "from 1 sale",
        _ => $"from {SaleCount} sales"
    };

    // A dash rather than "+$ 0.00" where nothing has happened. Zero stated in the
    // same format as a real figure reads as a measurement; a dash reads as "none",
    // which is what it is.
    public string RealizedDisplay => HasRealized ? RealizedFormatted : "—";
    public string RealizedDisplayColor => HasRealized ? RealizedColor : "#64748B";

    public bool HasDividend => DividendIncome > 0;
    public string DividendFormatted => $"+$ {DividendIncome:N2}";
    public string DividendDisplay => HasDividend ? DividendFormatted : "—";
    public string DividendDisplayColor => HasDividend ? "#34D399" : "#64748B";

    public string TotalEarnedFormatted => TotalEarned >= 0
        ? $"+$ {TotalEarned:N2}"
        : $"-$ {Math.Abs(TotalEarned):N2}";

    public string TotalEarnedColor => TotalEarned >= 0 ? "#10B981" : "#EF4444";

    public string PortfolioShareFormatted =>
        PortfolioShare > 0 ? $"{PortfolioShare:N1}% of portfolio" : string.Empty;

    /// <summary>
    /// The position in one sentence, because that is the question actually being
    /// asked: how much went into this, and how much has it made.
    ///
    /// Every number in it is on the row already, spread across five columns. Reading
    /// "$ 1,240.00 · $ 1,512.30 · +$ 272.30" left to right is arithmetic the reader
    /// should not have to do to reach a plain answer.
    /// </summary>
    public string EarningsSentence
    {
        get
        {
            if (!HasPrice)
                return $"You put in {InvestedFormatted}. What it is worth now is unknown — this asset has no price.";

            var verb = ProfitLoss >= 0 ? "made" : "lost";
            var amount = $"$ {Math.Abs(ProfitLoss):N2}";

            var sentence =
                $"You put in {InvestedFormatted}, it is worth {CurrentValueFormatted} — " +
                $"{verb} {amount} ({ProfitLossPercentageFormatted}).";

            // Named rather than left inside the total. A position that is flat after
            // fees is a different thing to own than one that is flat before them, and
            // the fee is the part the market cannot give back.
            if (HasFees) sentence += $" $ {Fees:N2} of that was commission.";

            if (HasRealized)
            {
                var banked = RealizedProfit >= 0 ? "banked" : "lost";
                sentence += $" Plus $ {Math.Abs(RealizedProfit):N2} already {banked} {RealizedNote}.";
            }

            // Said here as well as on the row, because the row is collapsed by
            // default and this figure is the one thing on the screen that is only as
            // current as the last time somebody typed it.
            if (IsHandPriced) sentence += $" {HandPricedNote}";

            return sentence;
        }
    }

    /// <summary>Unit cost, labelled — a bare "$ 2.17" under a total says nothing about which it is.</summary>
    public string AverageCostNote => TotalQuantity <= 0
        ? string.Empty
        : HasFees
            ? $"at $ {PriceFormat.Money(AverageCost)} each, fees in"
            : $"at $ {PriceFormat.Money(AverageCost)} each";

    public string FeesFormatted => $"$ {Fees:N2}";

    /// <summary>What the commission cost as a share of the position — the drag before any move.</summary>
    public string FeeDragFormatted => TotalPaid > 0 ? $"{Fees / TotalPaid * 100:N2}% of cost" : string.Empty;

    /// <summary>What one unit is worth now, against what it cost — the per-share story.</summary>
    public string PerUnitSentence => !HasPrice || TotalQuantity <= 0
        ? string.Empty
        : $"now $ {PriceFormat.Money(CurrentValue / TotalQuantity)} each";

    /// <summary>
    /// Spells out what is missing on the position's summary row, including the
    /// money involved — "no price" alone does not say how much is unaccounted for.
    /// </summary>
    public string PriceWarningText
    {
        get
        {
            if (UnpricedLotCount == 0) return string.Empty;

            var cost = $"$ {UnpricedCost:N2} at cost";

            return UnpricedLotCount == LotCount
                ? $"No price available — enter one by hand ({cost})"
                : $"{UnpricedLotCount} of {LotCount} purchases have no price ({cost})";
        }
    }

    public string LotSummary => LotCount == 1 ? "1 purchase" : $"{LotCount} purchases";

    /// <summary>
    /// "Put in $ 1,240.00 → $ 1,512.30" on the summary row. The two figures are in
    /// columns further along the row as well, but side by side with an arrow between
    /// them they state the thing the columns only imply.
    /// </summary>
    public string InvestedToValueSummary => HasPrice
        ? $"put in {InvestedFormatted} → {CurrentValueFormatted}"
        : $"put in {InvestedFormatted} → no price";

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
