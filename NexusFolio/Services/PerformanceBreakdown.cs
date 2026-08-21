using System;
using System.Collections.Generic;
using NexusFolio.Models;

namespace NexusFolio.Services;

/// <summary>
/// Splits performance into the windows people actually ask about — today, this week,
/// this month, and so on — with deposits and withdrawals taken out of the answer.
///
/// The whole point is the last part. "How much did I make this month" is not the
/// change in what the account is worth: paying $100 in makes the account $100 bigger
/// without earning a penny, and selling a holding makes it no smaller. Both are
/// removed here by measuring the gap between value and cost instead of the value
/// itself — a deposit lifts both by the same amount, so the gap does not move.
///
/// Pure arithmetic over an already-built history, so the awkward parts (portfolios
/// younger than the window, days the market was shut) are testable without a network.
/// </summary>
public static class PerformanceBreakdown
{
    /// <summary>
    /// Measures every window against the live figures.
    /// </summary>
    /// <param name="history">Daily value and cost, oldest first.</param>
    /// <param name="liveValue">
    /// What everything is worth right now — open positions at live prices plus the
    /// proceeds of anything sold. Must be built the same way as the history's value
    /// or the newest reading would not be comparable with the older ones.
    /// </param>
    /// <param name="liveCost">Money paid in for all of it, sold lots included.</param>
    public static List<PeriodReturn> Build(
        IReadOnlyList<HistoryPoint> history, decimal liveValue, decimal liveCost, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var results = new List<PeriodReturn>();

        foreach (var (label, start) in Windows(today))
            results.Add(Measure(history, liveValue, liveCost, label, start, today));

        return results;
    }

    /// <summary>
    /// The windows, shortest first. "This week" and "this month" run from the start
    /// of the current week and month rather than seven or thirty days back: someone
    /// asking what they made this month means the calendar month.
    /// </summary>
    private static IEnumerable<(string Label, DateOnly Start)> Windows(DateOnly today)
    {
        yield return ("Today", today);
        yield return ("This week", StartOfWeek(today));
        yield return ("This month", new DateOnly(today.Year, today.Month, 1));
        yield return ("2 months", today.AddMonths(-2));
        yield return ("3 months", today.AddMonths(-3));
        yield return ("6 months", today.AddMonths(-6));
        yield return ("1 year", today.AddYears(-1));
    }

    /// <summary>Monday, matching how a week is counted in Turkey.</summary>
    private static DateOnly StartOfWeek(DateOnly date)
    {
        var offset = ((int)date.DayOfWeek + 6) % 7; // Sunday is 0, and comes last here
        return date.AddDays(-offset);
    }

    private static PeriodReturn Measure(
        IReadOnlyList<HistoryPoint> history, decimal liveValue, decimal liveCost,
        string label, DateOnly start, DateOnly today)
    {
        var empty = new PeriodReturn { Label = label, HasData = false };

        if (history.Count == 0) return empty;

        // The baseline is the last reading before the window opens — the closing
        // position the window is measured against. For "today" that is yesterday's
        // close; for "this month" it is the last close of last month.
        HistoryPoint? baseline = null;
        var partial = false;

        foreach (var point in history)
        {
            if (point.Date >= start) break;
            baseline = point;
        }

        if (baseline is null)
        {
            // Nothing recorded before the window opened: the portfolio is younger
            // than the question. Measure from the first day there is and label it,
            // rather than reporting a full year's return on a three-day-old account.
            baseline = history[0];
            partial = true;
        }

        var from = baseline.Value;
        var gain = (liveValue - liveCost) - from.ProfitLoss;

        // The window opens on the baseline's own date when the portfolio is younger
        // than the question, and on the date asked for otherwise.
        var opened = partial ? from.Date : start;
        var basis = AverageCapital(history, from, opened, liveCost, today);

        return new PeriodReturn
        {
            Label = label,
            HasData = true,
            Gain = gain,
            Percentage = basis > 0 ? gain / basis * 100m : 0m,
            From = from.Date,
            IsPartial = partial
        };
    }

    /// <summary>
    /// The money actually at work over the window, averaged across the days it stood
    /// there.
    ///
    /// The obvious denominator — what was invested on the opening day — is wrong for
    /// any window money was added during, and not by a little. A portfolio that opened
    /// with $23 and was topped up to $88 four days later earned its gain on the $88,
    /// but dividing by the opening $23 reported a 46% return where the honest figure
    /// was nearer 15%. The money added is in the numerator, because it earned, and
    /// absent from the denominator, as though it had never arrived. The smaller the
    /// opening day is against the top-ups, the more the percentage inflates — so the
    /// figure is at its most wrong exactly when someone has just started investing.
    ///
    /// Each day's capital is therefore weighted by how long it stood. Weighted by days
    /// rather than by readings, because the readings are trading days: a deposit made
    /// on a Friday would otherwise have the whole weekend counted as one day. A dollar
    /// present for one day of a thirty-day window contributes a thirtieth of itself,
    /// which is what "the money that earned this" means.
    ///
    /// This keeps Gain and Percentage reconcilable — the percentage is the gain over a
    /// real quantity of money — which a time-weighted return would not.
    /// </summary>
    private static decimal AverageCapital(
        IReadOnlyList<HistoryPoint> history,
        HistoryPoint from,
        DateOnly opened,
        decimal liveCost,
        DateOnly today)
    {
        var cost = from.Cost;
        var since = opened;

        decimal weighted = 0m;
        var days = 0;

        foreach (var point in history)
        {
            if (point.Date <= opened) continue;
            if (point.Date > today) break;

            var span = point.Date.DayNumber - since.DayNumber;
            weighted += cost * span;
            days += span;

            cost = point.Cost;
            since = point.Date;
        }

        // The stretch from the last reading to now, at what is invested today. Without
        // it the most recent deposit is missing from the denominator altogether, which
        // is the error this method exists to remove.
        var tail = today.DayNumber - since.DayNumber;
        if (tail > 0)
        {
            weighted += liveCost * tail;
            days += tail;
        }

        // A window with no elapsed days — "today", before a close has been recorded for
        // it — has nothing to average, so the capital at its open stands.
        if (days <= 0) return from.Cost > 0 ? from.Cost : liveCost;

        return weighted / days;
    }
}
