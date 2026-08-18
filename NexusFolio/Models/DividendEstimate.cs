using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Services;

namespace NexusFolio.Models;

/// <summary>
/// What a holding should have been paid in dividends, worked out from the payment
/// dates the price service publishes.
///
/// Dividends were entered by hand, which meant they were mostly not entered at all —
/// a payment arrives in an account weeks after the ex-dividend date, and nobody goes
/// back to a portfolio tracker to record it. On a dividend-paying position held for
/// a year that is a material part of the return simply missing.
///
/// This is an estimate and is treated as one. It cannot know about withholding tax,
/// a payment the broker has not passed on yet, or a stock held through a fund. So
/// nothing is written automatically: the figure is proposed beside whatever is
/// already recorded, and applying it is a decision.
/// </summary>
public class DividendEstimate
{
    public int PortfolioId { get; init; }
    public string Symbol { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;

    /// <summary>What is recorded against the position today.</summary>
    public decimal Recorded { get; init; }

    /// <summary>What the payment history implies, in USD.</summary>
    public decimal Estimated { get; init; }

    /// <summary>Payments counted — those with an ex-date on or after the purchase.</summary>
    public int PaymentCount { get; init; }

    public DateOnly? LastPaid { get; init; }

    public decimal Difference => Estimated - Recorded;

    /// <summary>
    /// Whether this is worth showing. A cent of drift is rounding, not a finding, and
    /// a list of those buries the positions where a real payment went unrecorded.
    /// </summary>
    public bool IsWorthApplying => PaymentCount > 0 && Math.Abs(Difference) >= 0.01m;

    // --- Display helpers ---------------------------------------------------

    public string RecordedFormatted => $"$ {Recorded:N2}";
    public string EstimatedFormatted => $"$ {Estimated:N2}";

    public string DifferenceFormatted => Difference >= 0
        ? $"+$ {Difference:N2}"
        : $"-$ {Math.Abs(Difference):N2}";

    public string DifferenceColor => Difference >= 0 ? "#34D399" : "#FBBF24";

    public string PaymentSummary
    {
        get
        {
            var count = PaymentCount == 1 ? "1 payment" : $"{PaymentCount} payments";

            return LastPaid is { } last
                ? $"{count} since you bought · last {last:MMM d, yyyy}"
                : count;
        }
    }

    /// <summary>
    /// Whether an asset is the kind that can pay a dividend at all.
    ///
    /// Read off the symbol's shape rather than the catalog category, because it has
    /// to hold for a ticker typed in by hand that the catalog has never heard of.
    /// Crypto pairs, futures, currency pairs and indices never pay one, and asking
    /// anyway turns a five-request lookup into a thirteen-request one — each of which
    /// can sit on a twenty-second timeout when the source is slow.
    /// </summary>
    public static bool CanPayDividends(string symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return false;

        var trimmed = symbol.Trim();

        // ^GSPC and friends are index levels, not instruments anyone holds.
        if (trimmed.StartsWith('^')) return false;

        // TRY=X is a rate; GC=F is a futures contract. Neither distributes anything.
        if (trimmed.EndsWith("=X", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith("=F", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Crypto is quoted as a pair — BTC-USD, ETH-EUR. The suffix is a three-letter
        // currency code, which is what separates it from BRK-B.
        var dash = trimmed.LastIndexOf('-');
        if (dash > 0)
        {
            var suffix = trimmed[(dash + 1)..];
            if (suffix.Length == 3 && suffix.All(char.IsLetter)) return false;

            // Gram gold and silver are catalog inventions priced off a futures
            // contract; the contract pays nothing and neither do they.
            if (suffix.Equals("GRAM", StringComparison.OrdinalIgnoreCase)) return false;
        }

        return true;
    }

    /// <summary>
    /// Works out the estimate for each position from its payment history.
    /// </summary>
    /// <param name="positions">Open positions. Hand-priced ones are skipped — no feed carries them.</param>
    /// <param name="paymentsBySymbol">Symbol → the payments the source published, per unit.</param>
    /// <param name="rateOn">Currency and date → units per USD on that date, or null when unknown.</param>
    public static List<DividendEstimate> Build(
        IReadOnlyList<PortfolioItem> positions,
        IReadOnlyDictionary<string, IReadOnlyList<DividendPayment>> paymentsBySymbol,
        Func<string, DateOnly, decimal?> rateOn)
    {
        var results = new List<DividendEstimate>();

        foreach (var position in positions)
        {
            if (position.IsManualPrice) continue;
            if (!paymentsBySymbol.TryGetValue(position.Symbol, out var payments) || payments.Count == 0) continue;

            var boughtOn = DateOnly.FromDateTime(position.PurchaseDate);

            decimal total = 0m;
            var counted = 0;
            DateOnly? last = null;

            foreach (var payment in payments)
            {
                // The ex-dividend date decides entitlement: buying the day after it
                // does not earn this payment, however soon after it settled.
                if (payment.Date < boughtOn) continue;

                var perUnitUsd = payment.AmountPerUnit;

                if (!string.Equals(payment.Currency, "USD", StringComparison.OrdinalIgnoreCase))
                {
                    // Converted at the rate on the day it was paid, not today's: a
                    // lira dividend from last year was worth what it was worth then.
                    var rate = rateOn(payment.Currency, payment.Date);
                    if (rate is null or <= 0) continue;

                    perUnitUsd /= rate.Value;
                }

                total += perUnitUsd * position.Quantity;
                counted++;
                last = payment.Date;
            }

            results.Add(new DividendEstimate
            {
                PortfolioId = position.Id,
                Symbol = position.Symbol,
                Name = position.CompanyName,
                Recorded = position.DividendIncome,
                Estimated = total,
                PaymentCount = counted,
                LastPaid = last
            });
        }

        return results
            .Where(r => r.IsWorthApplying)
            .OrderByDescending(r => Math.Abs(r.Difference))
            .ToList();
    }
}
