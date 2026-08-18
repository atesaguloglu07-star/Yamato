using System;
using System.Collections.Generic;
using System.Linq;

namespace NexusFolio.Models;

/// <summary>
/// What the portfolio did to your purchasing power, rather than to your balance.
///
/// The two are not the same thing in Turkey, and the gap is not small: money that
/// grew 40% over a year of 60% inflation bought less at the end of it than at the
/// start. Every other figure in this app answers "how many lira do I have"; this one
/// answers "can I buy more than I could before", which is the question the money was
/// saved for.
///
/// Deliberately not automatic. There is no reliable free feed for Turkish CPI, and
/// guessing a rate — or quietly using last year's — would produce a confident number
/// that is wrong in a way nobody could see. The rate is entered by hand, and until
/// it is, none of this is shown.
/// </summary>
public class RealReturn
{
    /// <summary>What was paid in, converted at the rate on each purchase date.</summary>
    public decimal InvestedTry { get; init; }

    /// <summary>
    /// What that money would need to be worth today just to have kept up — the
    /// break-even line inflation moves out from under you.
    /// </summary>
    public decimal InflationAdjustedTry { get; init; }

    /// <summary>What the portfolio is worth today in lira, holdings plus sale proceeds.</summary>
    public decimal ValueTry { get; init; }

    /// <summary>The rate used to price today's holdings, in lira per USD.</summary>
    public decimal RateNow { get; init; }

    /// <summary>The annual rate the adjustment used, as a percentage.</summary>
    public decimal AnnualInflation { get; init; }

    /// <summary>How many purchases went into this. 0 means there was nothing to measure.</summary>
    public int Contributions { get; init; }

    public bool HasData => Contributions > 0 && InvestedTry > 0 && RateNow > 0;

    // --- Nominal: what the balance did -------------------------------------

    public decimal NominalGainTry => ValueTry - InvestedTry;

    public decimal NominalPercentage =>
        InvestedTry > 0 ? NominalGainTry / InvestedTry * 100m : 0m;

    // --- Real: what your purchasing power did ------------------------------

    public decimal RealGainTry => ValueTry - InflationAdjustedTry;

    public decimal RealPercentage =>
        InflationAdjustedTry > 0 ? RealGainTry / InflationAdjustedTry * 100m : 0m;

    /// <summary>The real gain in dollars, for consistency with the rest of the app.</summary>
    public decimal RealGainUsd => RateNow > 0 ? RealGainTry / RateNow : 0m;

    /// <summary>What inflation alone took, in lira. Always the gap between the two figures.</summary>
    public decimal InflationCostTry => InflationAdjustedTry - InvestedTry;

    public bool IsAhead => RealGainTry >= 0;

    // --- Display helpers ---------------------------------------------------

    public string InvestedFormatted => Lira(InvestedTry);
    public string InflationAdjustedFormatted => Lira(InflationAdjustedTry);
    public string ValueFormatted => Lira(ValueTry);
    public string InflationCostFormatted => Lira(InflationCostTry);

    public string NominalFormatted => Signed(NominalGainTry);
    public string NominalPercentageFormatted => $"{NominalPercentage:+0.0;-0.0;0.0}%";

    public string RealFormatted => Signed(RealGainTry);
    public string RealPercentageFormatted => $"{RealPercentage:+0.0;-0.0;0.0}%";
    public string RealColor => IsAhead ? "#10B981" : "#EF4444";
    public string RealArrow => IsAhead ? "▲" : "▼";

    /// <summary>
    /// The finding in a sentence. The interesting case is a portfolio that is up on
    /// paper and behind in real terms, where the headline figure is not wrong so much
    /// as answering a question nobody asked.
    /// </summary>
    public string Verdict
    {
        get
        {
            if (!HasData) return string.Empty;

            // The magnitude on its own, with the direction carried by the word. Pairing
            // a signed figure with "behind" reads as a double negative — "-₺48.63
            // behind where you started" says the opposite of what it means.
            var kept = IsAhead ? "ahead of" : "behind";

            return $"You put in {InvestedFormatted}. To have kept pace with {AnnualInflation:N0}% inflation " +
                   $"it would need to be {InflationAdjustedFormatted} today; it is {ValueFormatted}. " +
                   $"That leaves you ₺ {Math.Abs(RealGainTry):N2} {kept} where you started, " +
                   "in what the money can actually buy.";
        }
    }

    private static string Lira(decimal value) => $"₺ {value:N2}";

    private static string Signed(decimal value) =>
        value >= 0 ? $"+₺ {value:N2}" : $"-₺ {Math.Abs(value):N2}";

    /// <summary>
    /// Builds the comparison from open positions and closed trades together.
    ///
    /// Each purchase is converted at the rate on the day the money actually left the
    /// account, then carried forward at the inflation rate for as long as it has been
    /// invested. Converting everything at today's rate instead would fold the entire
    /// currency move into the inflation figure and make the two indistinguishable.
    ///
    /// Sale proceeds count at their nominal lira value: cash does not grow, and
    /// pretending otherwise would credit the portfolio for money sitting still.
    /// </summary>
    /// <param name="rateOn">Purchase date → lira per USD on that date, or null when unknown.</param>
    /// <param name="rateNow">Lira per USD right now.</param>
    /// <param name="annualInflationPercent">Annual inflation, as a percentage. 0 disables the whole comparison.</param>
    public static RealReturn Build(
        IReadOnlyList<PortfolioItem> positions,
        IReadOnlyList<SaleItem> sales,
        Func<DateOnly, decimal?> rateOn,
        decimal rateNow,
        decimal annualInflationPercent,
        DateTime now)
    {
        var empty = new RealReturn { AnnualInflation = annualInflationPercent, RateNow = rateNow };

        if (annualInflationPercent <= 0 || rateNow <= 0) return empty;

        decimal invested = 0m;
        decimal adjusted = 0m;
        decimal value = 0m;
        var contributions = 0;

        var factor = 1m + (annualInflationPercent / 100m);

        foreach (var position in positions)
        {
            if (!position.HasPrice) continue;

            var rate = rateOn(DateOnly.FromDateTime(position.PurchaseDate));
            if (rate is null or <= 0) continue;

            var costTry = position.TotalCost * rate.Value;

            invested += costTry;
            adjusted += costTry * Compound(factor, position.PurchaseDate, now);
            value += position.CurrentValue * rateNow;
            contributions++;
        }

        foreach (var sale in sales)
        {
            var rate = rateOn(DateOnly.FromDateTime(sale.PurchaseDate));
            if (rate is null or <= 0) continue;

            var costTry = sale.CostBasis * rate.Value;

            invested += costTry;
            adjusted += costTry * Compound(factor, sale.PurchaseDate, now);

            // Proceeds at the rate on the day of the sale, and no compounding after
            // it: that is cash, and cash does not grow. It is also exactly why a sale
            // into a currency losing 60% a year is not the safe move it feels like.
            var saleRate = rateOn(DateOnly.FromDateTime(sale.SaleDate)) ?? rateNow;
            value += sale.Proceeds * saleRate;
            contributions++;
        }

        return new RealReturn
        {
            InvestedTry = invested,
            InflationAdjustedTry = adjusted,
            ValueTry = value,
            RateNow = rateNow,
            AnnualInflation = annualInflationPercent,
            Contributions = contributions
        };
    }

    /// <summary>
    /// Inflation compounded over the exact time held, not rounded to whole years.
    ///
    /// Done in double and returned as decimal: decimal has no Pow, and the alternative
    /// — rounding to whole years — would report no inflation at all on anything held
    /// less than twelve months, which is most of a young portfolio.
    /// </summary>
    private static decimal Compound(decimal annualFactor, DateTime from, DateTime to)
    {
        var days = (to.Date - from.Date).TotalDays;
        if (days <= 0) return 1m;

        return (decimal)Math.Pow((double)annualFactor, days / 365.0);
    }
}
