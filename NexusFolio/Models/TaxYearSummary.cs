using System;
using System.Collections.Generic;
using System.Linq;

namespace NexusFolio.Models;

/// <summary>One category's share of a year's realized gains.</summary>
public class TaxCategoryLine
{
    public string Category { get; init; } = string.Empty;
    public decimal Realized { get; init; }
    public int SaleCount { get; init; }

    public string RealizedFormatted => Realized >= 0
        ? $"+$ {Realized:N2}"
        : $"-$ {Math.Abs(Realized):N2}";

    public string Color => Realized >= 0 ? "#10B981" : "#EF4444";

    public string SaleSummary => SaleCount == 1 ? "1 sale" : $"{SaleCount} sales";
}

/// <summary>
/// What was actually realized in one calendar year, which is the unit a tax return
/// is written in.
///
/// The app already knows every closed trade, but it reports them as one running
/// total that spans however long the portfolio has existed. Come March that figure
/// answers nothing: what is needed is "how much did I bank between January and
/// December", split by the kind of asset it came from, because different kinds are
/// treated differently.
///
/// Deliberately stops at the gain. No rate is applied and no liability is computed —
/// Turkish rules turn on holding periods, exemption thresholds, whether an asset is
/// listed and where it is held, and a number produced without all of that would be
/// wrong in a way that looks authoritative. This is the input to that calculation,
/// not the calculation.
/// </summary>
public class TaxYearSummary
{
    public int Year { get; init; }

    /// <summary>What the sales brought in, after selling commission.</summary>
    public decimal Proceeds { get; init; }

    /// <summary>What the sold units cost, including the commission paid to buy them.</summary>
    public decimal CostBasis { get; init; }

    /// <summary>Commission on both sides, already reflected in the two figures above.</summary>
    public decimal Fees { get; init; }

    public int SaleCount { get; init; }

    public IReadOnlyList<TaxCategoryLine> ByCategory { get; init; } = Array.Empty<TaxCategoryLine>();

    public decimal Realized => Proceeds - CostBasis;

    /// <summary>Gains only. Some regimes tax these before any losses are offset against them.</summary>
    public decimal Gains { get; init; }

    /// <summary>Losses only, as a positive number.</summary>
    public decimal Losses { get; init; }

    public bool IsCurrentYear { get; init; }

    // --- Display helpers ---------------------------------------------------

    public string YearLabel => IsCurrentYear ? $"{Year} (so far)" : Year.ToString();

    public string RealizedFormatted => Realized >= 0
        ? $"+$ {Realized:N2}"
        : $"-$ {Math.Abs(Realized):N2}";

    public string RealizedColor => Realized >= 0 ? "#10B981" : "#EF4444";

    public string ProceedsFormatted => $"$ {Proceeds:N2}";
    public string CostBasisFormatted => $"$ {CostBasis:N2}";
    public string GainsFormatted => $"+$ {Gains:N2}";
    public string LossesFormatted => $"-$ {Losses:N2}";
    public string FeesFormatted => $"$ {Fees:N2}";

    public bool HasLosses => Losses > 0;

    public string SaleSummary => SaleCount == 1 ? "1 sale" : $"{SaleCount} sales";

    /// <summary>
    /// Gains and losses side by side, because they do not always simply net off. A
    /// year of +$4,000 and -$3,000 is a different filing from a flat +$1,000, and the
    /// single net figure hides which one happened.
    /// </summary>
    public string GrossSummary => HasLosses
        ? $"{GainsFormatted} in gains against {LossesFormatted} in losses"
        : $"{GainsFormatted} in gains, no losing trades";

    /// <summary>
    /// Builds one row per calendar year that had a sale in it, newest first.
    ///
    /// Years with no sales are left out rather than listed as zero: an empty year is
    /// not a fact about the portfolio, and a list padded with them buries the years
    /// that need attention.
    /// </summary>
    public static List<TaxYearSummary> Build(
        IReadOnlyList<SaleItem> sales,
        IReadOnlyDictionary<string, string> categoryBySymbol,
        int currentYear)
    {
        return sales
            .GroupBy(s => s.SaleDate.Year)
            .Select(year => new TaxYearSummary
            {
                Year = year.Key,
                IsCurrentYear = year.Key == currentYear,
                Proceeds = year.Sum(s => s.Proceeds),
                CostBasis = year.Sum(s => s.CostBasis),
                Fees = year.Sum(s => s.TotalFees),
                SaleCount = year.Count(),
                Gains = year.Where(s => s.RealizedProfitLoss > 0).Sum(s => s.RealizedProfitLoss),
                Losses = Math.Abs(year.Where(s => s.RealizedProfitLoss < 0).Sum(s => s.RealizedProfitLoss)),

                ByCategory = year
                    .GroupBy(s => categoryBySymbol.TryGetValue(s.Symbol, out var c) ? c : "Other",
                             StringComparer.OrdinalIgnoreCase)
                    .Select(category => new TaxCategoryLine
                    {
                        Category = category.Key,
                        Realized = category.Sum(s => s.RealizedProfitLoss),
                        SaleCount = category.Count()
                    })
                    .OrderByDescending(c => Math.Abs(c.Realized))
                    .ToList()
            })
            .OrderByDescending(y => y.Year)
            .ToList();
    }
}
