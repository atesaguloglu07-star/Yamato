using System;
using System.Collections.Generic;
using System.Linq;

namespace NexusFolio.Models;

/// <summary>
/// What one asset has actually earned, from every source at once: the gain still on
/// paper, the profit already banked from selling some of it, and any dividends it
/// paid along the way.
///
/// The portfolio table can only answer this for what is still held. Sell a holding
/// in full and it leaves the table entirely, taking the record of what it made with
/// it — so the asset that produced the largest profit of the year could be the one
/// asset nothing on screen mentions. This is built from the open positions and the
/// closed trades together, which is the only way the answer stays true after a sale.
/// </summary>
public class AssetContribution
{
    public string Symbol { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;

    /// <summary>Cost of what is still held. Excludes lots that cannot be priced.</summary>
    public decimal OpenCost { get; init; }

    /// <summary>What those holdings are worth now.</summary>
    public decimal OpenValue { get; init; }

    /// <summary>Profit banked by selling — this no longer moves with the market.</summary>
    public decimal Realized { get; init; }

    public decimal Dividends { get; init; }

    /// <summary>How many units are still held. 0 means the position was closed out.</summary>
    public decimal QuantityHeld { get; init; }

    /// <summary>Cost of any lot the price service could not value, kept out of the maths above.</summary>
    public decimal UnpricedCost { get; init; }

    public int SaleCount { get; init; }

    /// <summary>
    /// Every commission this asset has cost, open lots and closed trades together.
    ///
    /// Already subtracted from <see cref="Total"/> — reported separately because a
    /// position that is flat after fees is a different thing to own than one that is
    /// flat before them, and only one of those is worth repeating.
    /// </summary>
    public decimal Fees { get; init; }

    public bool HasFees => Fees > 0;

    public string FeesFormatted => $"$ {Fees:N2}";

    /// <summary>Gain not yet taken — still moves with every tick.</summary>
    public decimal Open => OpenValue - OpenCost;

    /// <summary>Everything this asset has produced.</summary>
    public decimal Total => Open + Realized + Dividends;

    /// <summary>
    /// Return against the money that went in. Realized profit is measured against the
    /// cost of the units that were sold, which is no longer in <see cref="OpenCost"/>,
    /// so <see cref="TotalCost"/> adds it back — otherwise an asset sold at a profit
    /// and then bought again reports a percentage against a fraction of its cost.
    /// </summary>
    public decimal RealizedCost { get; init; }

    public decimal TotalCost => OpenCost + RealizedCost;

    public decimal TotalPercentage => TotalCost > 0 ? Total / TotalCost * 100 : 0m;

    public bool IsClosed => QuantityHeld <= 0;
    public bool HasUnpriced => UnpricedCost > 0;

    // --- Display helpers ---------------------------------------------------

    public string InvestedFormatted => $"$ {TotalCost:N2}";
    public string ValueFormatted => $"$ {OpenValue:N2}";

    public string TotalFormatted => Total >= 0 ? $"+$ {Total:N2}" : $"-$ {Math.Abs(Total):N2}";
    public string TotalPercentageFormatted => TotalCost > 0 ? $"{TotalPercentage:+0.00;-0.00;0.00}%" : "—";
    public string TotalColor => Total >= 0 ? "#10B981" : "#EF4444";
    public string TotalArrow => Total >= 0 ? "▲" : "▼";

    /// <summary>
    /// Where the figure came from, spelled out. A single number labelled "earned"
    /// invites the question it does not answer — whether that is money in hand or a
    /// price that could give it all back tomorrow.
    /// </summary>
    public string SourceSummary
    {
        get
        {
            var parts = new List<string>();

            if (Open != 0m) parts.Add($"{Open:+0.00;-0.00;0.00} on paper");
            if (Realized != 0m) parts.Add($"{Realized:+0.00;-0.00;0.00} banked");
            if (Dividends > 0m) parts.Add($"+{Dividends:N2} dividends");
            if (HasFees) parts.Add($"after {Fees:N2} fees");

            if (parts.Count == 0) return IsClosed ? "closed out, flat" : "no movement yet";

            return string.Join("  ·  ", parts);
        }
    }

    public string StatusNote => IsClosed
        ? "sold out"
        : HasUnpriced
            ? $"$ {UnpricedCost:N2} unpriced"
            : PriceFormat.Quantity(QuantityHeld) + " held";

    /// <summary>Bar width against a fixed track, scaled to the largest figure in the list.</summary>
    public double BarWidth { get; set; }

    public const double BarTrack = 130;

    /// <summary>
    /// Builds one row per asset, from what is held and what was sold together.
    ///
    /// Rows are ordered by size of contribution, largest first, with losses at the
    /// bottom — the question "what made me money" is answered by the top of the list
    /// and "what cost me money" by the bottom, without any sorting by the reader.
    /// </summary>
    public static List<AssetContribution> Build(
        IReadOnlyList<PortfolioItem> positions,
        IReadOnlyList<SaleItem> sales)
    {
        var symbols = positions.Select(p => p.Symbol)
            .Concat(sales.Select(s => s.Symbol))
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var rows = new List<AssetContribution>();

        foreach (var symbol in symbols)
        {
            var lots = positions.Where(p => Same(p.Symbol, symbol)).ToList();
            var trades = sales.Where(s => Same(s.Symbol, symbol)).ToList();

            // Only priced lots go into the value maths. An unpriced one counted at zero
            // would report its whole cost as a loss, which is a claim about the market
            // rather than about a symbol the price service does not carry.
            var priced = lots.Where(l => l.HasPrice).ToList();

            rows.Add(new AssetContribution
            {
                Symbol = symbol,
                Name = lots.Select(l => l.CompanyName)
                           .Concat(trades.Select(t => t.CompanyName))
                           .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? symbol,
                // TotalCost, so the commission paid to open each lot is counted as
                // part of what the asset cost rather than quietly forgiven.
                OpenCost = priced.Sum(l => l.TotalCost),
                OpenValue = priced.Sum(l => l.CurrentPrice * l.Quantity),
                UnpricedCost = lots.Where(l => !l.HasPrice).Sum(l => l.TotalCost),
                Fees = lots.Sum(l => l.Fee) + trades.Sum(t => t.TotalFees),
                QuantityHeld = lots.Sum(l => l.Quantity),
                Dividends = lots.Sum(l => l.DividendIncome),
                Realized = trades.Sum(t => t.RealizedProfitLoss),
                RealizedCost = trades.Sum(t => t.CostBasis),
                SaleCount = trades.Count
            });
        }

        var ordered = rows.OrderByDescending(r => r.Total).ToList();

        // The bar is scaled to the largest movement in either direction, so a big loss
        // and a big gain are drawn at the same length rather than the losses being
        // squashed against a scale set by the winners.
        var widest = ordered.Count == 0 ? 0m : ordered.Max(r => Math.Abs(r.Total));
        foreach (var row in ordered)
        {
            row.BarWidth = widest > 0
                ? Math.Max(3, BarTrack * (double)(Math.Abs(row.Total) / widest))
                : 0;
        }

        return ordered;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
