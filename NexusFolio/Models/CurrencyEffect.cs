using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Services;

namespace NexusFolio.Models;

/// <summary>
/// Splits what a foreign-currency holding earned into the part that came from the
/// asset and the part that came from the exchange rate.
///
/// A portfolio kept in dollars reports those as one number, and for anyone holding
/// Borsa Istanbul stocks that number answers the wrong question. A share can be up
/// 30% in lira and down in dollars over the same weeks; the app would show a loss
/// and say nothing about which of the two things happened. One of them is a decision
/// about a company, the other is a decision about a currency, and they are not
/// improved by being averaged together.
///
/// The arithmetic: value and cost are both in USD, so
///     value / cost  =  (asset return in local currency) × (rate at purchase / rate now)
/// The second factor is the currency's whole contribution. What it leaves over is the
/// asset's, which keeps the two parts adding back up to the total exactly.
/// </summary>
public class CurrencyEffect
{
    public string Symbol { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;

    /// <summary>The currency the asset actually trades in — "TRY" for Borsa Istanbul.</summary>
    public string Currency { get; init; } = string.Empty;

    /// <summary>What the holding cost, in USD.</summary>
    public decimal Cost { get; init; }

    /// <summary>What it is worth now, in USD.</summary>
    public decimal Value { get; init; }

    /// <summary>
    /// Units of local currency per USD on the day it was bought, weighted by the cost
    /// of each lot. Several purchases at different rates average into one figure the
    /// same way their prices do.
    /// </summary>
    public decimal RateAtPurchase { get; init; }

    /// <summary>Units of local currency per USD right now.</summary>
    public decimal RateNow { get; init; }

    public bool IsMeasurable => Cost > 0 && RateAtPurchase > 0 && RateNow > 0;

    public decimal Total => Value - Cost;

    /// <summary>
    /// What the exchange rate did to this holding, in dollars.
    ///
    /// Negative when the local currency weakened: the asset can be worth more lira
    /// than it cost and still be worth fewer dollars, which is the case this whole
    /// class exists to make visible.
    /// </summary>
    public decimal FromCurrency =>
        IsMeasurable ? Cost * ((RateAtPurchase / RateNow) - 1m) : 0m;

    /// <summary>
    /// What the asset itself did, in dollars — the remainder.
    ///
    /// Taken as the remainder rather than computed separately so the two parts add
    /// back to the total exactly. Computed independently they would leave a
    /// cross-term unaccounted for, and a breakdown whose parts do not sum to the
    /// whole invites more doubt than it removes.
    /// </summary>
    public decimal FromAsset => IsMeasurable ? Total - FromCurrency : Total;

    /// <summary>How far the currency itself has moved since the purchase, as a percentage.</summary>
    public decimal RateChangePercentage =>
        RateAtPurchase > 0 ? (RateNow - RateAtPurchase) / RateAtPurchase * 100m : 0m;

    // --- Display helpers ---------------------------------------------------

    public string CostFormatted => $"$ {Cost:N2}";
    public string ValueFormatted => $"$ {Value:N2}";

    public string TotalFormatted => Money(Total);
    public string FromAssetFormatted => Money(FromAsset);
    public string FromCurrencyFormatted => Money(FromCurrency);

    public string TotalColor => Colour(Total);
    public string FromAssetColor => Colour(FromAsset);
    public string FromCurrencyColor => Colour(FromCurrency);

    /// <summary>"₺ 32.15 → ₺ 47.89" — where the rate was and where it is.</summary>
    public string RateSummary => IsMeasurable
        ? $"{Currency} {RateAtPurchase:N2} → {RateNow:N2} per $  ({RateChangePercentage:+0.0;-0.0;0.0}%)"
        : "Rate on the purchase date is unknown.";

    /// <summary>
    /// The finding in a sentence, because the interesting case is the one where the
    /// two halves point in opposite directions and the net figure hides both.
    /// </summary>
    public string Verdict
    {
        get
        {
            if (!IsMeasurable) return string.Empty;

            var asset = FromAsset >= 0 ? "gained" : "lost";
            var currency = FromCurrency >= 0 ? "added" : "cost you";

            return $"The asset {asset} $ {Math.Abs(FromAsset):N2}; the {Currency} rate " +
                   $"{currency} $ {Math.Abs(FromCurrency):N2}.";
        }
    }

    private static string Money(decimal value) =>
        value >= 0 ? $"+$ {value:N2}" : $"-$ {Math.Abs(value):N2}";

    private static string Colour(decimal value) => value >= 0 ? "#10B981" : "#EF4444";

    /// <summary>
    /// Builds one row per foreign-currency holding, largest position first.
    ///
    /// Dollar-denominated assets are left out entirely rather than listed with two
    /// zeroes: there is no exchange rate in their return, and a row saying so on
    /// every crypto holding would bury the handful of rows that mean something.
    /// </summary>
    /// <param name="positions">Open positions. Unpriced and hand-priced lots are skipped.</param>
    /// <param name="currencyOf">Symbol → the currency it trades in.</param>
    /// <param name="rateHistory">Currency → daily closes in units per USD.</param>
    /// <param name="liveRate">Currency → the rate right now, in units per USD.</param>
    public static List<CurrencyEffect> Build(
        IReadOnlyList<PortfolioItem> positions,
        Func<string, string> currencyOf,
        IReadOnlyDictionary<string, IReadOnlyList<PricePoint>> rateHistory,
        Func<string, decimal> liveRate)
    {
        var rows = new List<CurrencyEffect>();

        var foreign = positions
            // A hand-priced lot has no market price behind it, so there is no exchange
            // rate in its value to separate out either.
            .Where(p => p.HasPrice && !p.IsManualPrice)
            .Select(p => (Position: p, Currency: currencyOf(p.Symbol)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Currency) &&
                        !string.Equals(x.Currency, "USD", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => x.Position.Symbol, StringComparer.OrdinalIgnoreCase);

        foreach (var group in foreign)
        {
            var lots = group.Select(x => x.Position).ToList();
            var currency = group.First().Currency;

            rateHistory.TryGetValue(currency, out var history);
            var now = liveRate(currency);

            var cost = lots.Sum(l => l.TotalCost);

            // Weighted by cost: two purchases at different rates average the way their
            // prices do, not by counting each purchase once.
            decimal weighted = 0m;
            decimal weightedCost = 0m;

            foreach (var lot in lots)
            {
                var rate = history == null
                    ? null
                    : PortfolioSeriesBuilder.CloseOn(history, DateOnly.FromDateTime(lot.PurchaseDate));

                if (rate is null or <= 0) continue;

                weighted += rate.Value * lot.TotalCost;
                weightedCost += lot.TotalCost;
            }

            rows.Add(new CurrencyEffect
            {
                Symbol = group.Key,
                Name = lots[0].CompanyName,
                Currency = currency,
                Cost = cost,
                Value = lots.Sum(l => l.CurrentValue),

                // Zero when no lot's purchase date had a published rate — reported as
                // "unknown" rather than filled in with today's, which would claim the
                // currency had not moved at all.
                RateAtPurchase = weightedCost > 0 ? weighted / weightedCost : 0m,
                RateNow = now
            });
        }

        return rows.OrderByDescending(r => r.Value).ToList();
    }
}
