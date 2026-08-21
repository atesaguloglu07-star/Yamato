using System;
using System.Collections.Generic;
using System.Linq;

namespace NexusFolio.Models;

/// <summary>
/// How one slice of the portfolio is doing — crypto against gold against Turkish
/// stocks. The overall figure hides this: a portfolio flat overall may be carrying
/// a large gain in one place and an equal loss in another, and that is worth seeing.
/// </summary>
public class CategoryPerformance
{
    public string Category { get; init; } = string.Empty;
    public decimal Cost { get; init; }
    public decimal Value { get; init; }
    public int AssetCount { get; init; }

    public decimal ProfitLoss => Value - Cost;
    public decimal ProfitLossPercentage => Cost > 0 ? ProfitLoss / Cost * 100 : 0m;

    /// <summary>Share of the portfolio's current value, as a percentage.</summary>
    public double Share { get; init; }

    /// <summary>Width of the share bar, in pixels, against a fixed 200px track.</summary>
    public double BarWidth => Math.Max(2, Math.Min(BarTrack, BarTrack * Share / 100));

    public const double BarTrack = 200;

    public string ValueFormatted => $"$ {Value:N2}";
    public string CostFormatted => $"$ {Cost:N2}";
    public string ShareFormatted => $"{Share:N1}%";

    public string ProfitLossFormatted => ProfitLoss >= 0
        ? $"+$ {ProfitLoss:N2}"
        : $"-$ {Math.Abs(ProfitLoss):N2}";

    public string ProfitLossPercentageFormatted => $"{ProfitLossPercentage:+0.00;-0.00;0.00}%";
    public string ProfitLossColor => ProfitLoss >= 0 ? "#10B981" : "#EF4444";

    public string AssetSummary => AssetCount == 1 ? "1 asset" : $"{AssetCount} assets";

    /// <summary>
    /// Groups the open positions by the category each symbol belongs to.
    /// Anything the catalog does not recognise falls under "Other" rather than being
    /// dropped, so the parts always add up to the whole.
    /// </summary>
    public static List<CategoryPerformance> Build(
        IEnumerable<PortfolioItem> positions,
        IReadOnlyDictionary<string, string> categoryBySymbol)
    {
        var rows = positions
            // Only lots that can be valued today. Counting an unpriced lot's cost
            // against a value of zero reported the whole of it as a loss, so a single
            // symbol the price service does not carry dragged its entire category into
            // the red — a claim about a missing quote dressed up as a market movement.
            // The rest of the app already excludes them from both sides; this was the
            // one place that took the cost and left the value behind.
            .Where(p => p.HasPrice)
            .GroupBy(p => categoryBySymbol.TryGetValue(p.Symbol, out var c) ? c : "Other",
                     StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                Category = g.Key,
                Cost = g.Sum(p => p.TotalCost),
                Value = g.Sum(p => p.CurrentPrice * p.Quantity),
                Assets = g.Select(p => p.Symbol).Distinct(StringComparer.OrdinalIgnoreCase).Count()
            })
            .ToList();

        var total = rows.Sum(r => r.Value);

        return rows
            .Select(r => new CategoryPerformance
            {
                Category = r.Category,
                Cost = r.Cost,
                Value = r.Value,
                AssetCount = r.Assets,
                Share = total > 0 ? (double)(r.Value / total) * 100 : 0
            })
            .OrderByDescending(r => r.Value)
            .ToList();
    }
}
