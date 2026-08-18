using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NexusFolio.Models;

/// <summary>
/// A category's target share of the portfolio against what it actually holds.
///
/// A plan that lives in someone's head is not a plan they can be held to. Portfolios
/// drift by doing nothing at all — the part that went up becomes a larger share of
/// the whole, so the position you were most exposed to quietly becomes the one you
/// are most exposed to. Naming the intended shares turns that from something noticed
/// eventually into something the screen says.
///
/// The money figure matters more than the percentage. "Crypto is 8 points over"
/// requires arithmetic before it can be acted on; "$ 340 over" is the trade.
/// </summary>
public class AllocationTarget
{
    public string Category { get; init; } = string.Empty;

    /// <summary>The intended share, as a percentage. 0 means no target was set.</summary>
    public double Target { get; init; }

    /// <summary>What it actually holds, as a percentage of the portfolio.</summary>
    public double Actual { get; init; }

    public decimal Value { get; init; }

    /// <summary>The whole portfolio, so the drift can be stated in money.</summary>
    public decimal PortfolioValue { get; init; }

    public bool HasTarget => Target > 0;

    /// <summary>Percentage points away from the target. Positive means overweight.</summary>
    public double Drift => Actual - Target;

    /// <summary>
    /// What the drift is worth. This is the figure a decision is made from — a
    /// percentage still has to be turned into an amount before anyone can act on it.
    /// </summary>
    public decimal DriftValue => PortfolioValue * (decimal)(Drift / 100.0);

    /// <summary>
    /// Whether the gap is worth acting on. Under two points is noise: a portfolio
    /// moves that much on an ordinary day, and flagging it turns the whole panel
    /// amber permanently, which is the same as flagging nothing.
    /// </summary>
    public const double DriftThreshold = 2.0;

    public bool IsOffTarget => HasTarget && Math.Abs(Drift) >= DriftThreshold;

    // --- Display helpers ---------------------------------------------------

    public string TargetFormatted => HasTarget ? $"{Target:N0}%" : "—";
    public string ActualFormatted => $"{Actual:N1}%";
    public string ValueFormatted => $"$ {Value:N2}";

    public string DriftFormatted => !HasTarget
        ? string.Empty
        : $"{Drift:+0.0;-0.0;0.0} pts";

    public string DriftColor => !IsOffTarget ? "#64748B" : Drift > 0 ? "#FBBF24" : "#60A5FA";

    /// <summary>
    /// What to do about it, in money. Not phrased as advice — it states the size of
    /// the gap and leaves the decision alone.
    /// </summary>
    public string Action
    {
        get
        {
            if (!HasTarget) return "no target set";
            if (!IsOffTarget) return "on target";

            return Drift > 0
                ? $"$ {Math.Abs(DriftValue):N2} above target"
                : $"$ {Math.Abs(DriftValue):N2} below target";
        }
    }

    /// <summary>How much of the track the actual holding fills.</summary>
    public double ActualBarWidth => Math.Max(2, Math.Min(CategoryPerformance.BarTrack,
        CategoryPerformance.BarTrack * Actual / 100.0));

    /// <summary>
    /// Where the target marker sits on the same track, as a left margin.
    ///
    /// A string because WPF converts it to a Thickness on the way in, the same way
    /// the colour properties in this app arrive as hex and become brushes. Putting
    /// the tick on the bar's own track is what makes the gap a distance the eye can
    /// read rather than two numbers to subtract.
    /// </summary>
    public string TargetMarkerMargin
    {
        get
        {
            var offset = Math.Max(0, Math.Min(CategoryPerformance.BarTrack,
                CategoryPerformance.BarTrack * Target / 100.0));

            return $"{offset.ToString("0.##", CultureInfo.InvariantCulture)},0,0,0";
        }
    }

    public string TargetMarkerVisibility => HasTarget ? "Visible" : "Collapsed";

    // --- Storage -----------------------------------------------------------

    /// <summary>
    /// Targets are stored as "Crypto=40;Commodities=30".
    ///
    /// A settings row rather than a table of its own: there are a handful of
    /// categories, they change together, and a table would need a migration to add
    /// the next preference that looks exactly like this one.
    /// </summary>
    public static string Format(IReadOnlyDictionary<string, double> targets) =>
        string.Join(";", targets
            .Where(t => t.Value > 0)
            .Select(t => $"{t.Key}={t.Value.ToString("0.##", CultureInfo.InvariantCulture)}"));

    /// <summary>
    /// Reads the stored form back. Anything unparseable is skipped rather than
    /// throwing: a corrupted setting should cost the feature, not the app.
    /// </summary>
    public static Dictionary<string, double> Parse(string? stored)
    {
        var targets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(stored)) return targets;

        foreach (var entry in stored.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = entry.Split('=', 2);
            if (split.Length != 2) continue;

            var category = split[0].Trim();
            if (category.Length == 0) continue;

            if (double.TryParse(split[1].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var value)
                && value > 0)
            {
                targets[category] = value;
            }
        }

        return targets;
    }

    /// <summary>
    /// Pairs each category's actual share with its target.
    ///
    /// A category with a target but nothing held still gets a row — that is the whole
    /// point of having written the target down, and dropping it would hide the one
    /// case where the plan has not been started at all.
    /// </summary>
    public static List<AllocationTarget> Build(
        IReadOnlyList<CategoryPerformance> categories,
        IReadOnlyDictionary<string, double> targets)
    {
        var total = categories.Sum(c => c.Value);

        var rows = categories
            .Select(c => new AllocationTarget
            {
                Category = c.Category,
                Target = targets.TryGetValue(c.Category, out var t) ? t : 0,
                Actual = c.Share,
                Value = c.Value,
                PortfolioValue = total
            })
            .ToList();

        foreach (var (category, target) in targets)
        {
            if (rows.Any(r => string.Equals(r.Category, category, StringComparison.OrdinalIgnoreCase))) continue;

            rows.Add(new AllocationTarget
            {
                Category = category,
                Target = target,
                Actual = 0,
                Value = 0m,
                PortfolioValue = total
            });
        }

        // Furthest from target first: the rows that need a decision come to the top.
        return rows
            .OrderByDescending(r => r.HasTarget ? Math.Abs(r.Drift) : -1)
            .ThenByDescending(r => r.Value)
            .ToList();
    }
}
