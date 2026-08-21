using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;

namespace NexusFolio.Services;

/// <summary>
/// Rebuilds what the portfolio was worth on each past day, from the purchase dates
/// already recorded and the historical closing prices of the assets held.
///
/// This is pure arithmetic with no network access, which is the point: the awkward
/// parts here are date alignment and carrying values forward, and those need to be
/// testable without a live price service.
///
/// The rules it encodes:
///  • A position contributes nothing before its purchase date.
///  • Markets have different calendars — a stock has ~252 trading days a year while
///    crypto has 365, and exchange rates are published on their own schedule. So a
///    missing day never means "worth nothing"; the last known price is carried
///    forward instead.
///  • Hand-priced assets (TEFAS funds) have no history at all, so they are held flat
///    at their current price. That is an approximation, and the caller is told.
/// </summary>
public static class PortfolioSeriesBuilder
{
    /// <summary>
    /// Reads a series on a given day, using the most recent close at or before it.
    ///
    /// Returns null when the date falls before the series starts — that is genuinely
    /// unknown, and guessing would invent a value that never existed.
    /// </summary>
    public static decimal? CloseOn(IReadOnlyList<PricePoint> points, DateOnly date)
    {
        if (points.Count == 0) return null;

        decimal? carried = null;

        foreach (var point in points)
        {
            if (point.Date > date) break;
            carried = point.Close;
        }

        return carried;
    }

    /// <summary>
    /// Converts a series into USD using an exchange-rate series quoted as units per
    /// USD (the shape Yahoo returns for TRY=X). Rates are carried forward too, since
    /// currency and equity calendars do not line up.
    ///
    /// Days whose rate is not yet known are dropped rather than converted at a
    /// guessed rate — a wrong rate would silently distort the whole chart.
    /// </summary>
    public static SymbolSeries ToUsd(SymbolSeries series, IReadOnlyList<PricePoint> ratePerUsd)
    {
        if (string.Equals(series.Currency, "USD", StringComparison.OrdinalIgnoreCase))
            return series;

        var converted = new List<PricePoint>(series.Points.Count);

        foreach (var point in series.Points)
        {
            var rate = CloseOn(ratePerUsd, point.Date);
            if (rate is null or <= 0) continue;

            converted.Add(new PricePoint(point.Date, point.Close / rate.Value));
        }

        return new SymbolSeries { Symbol = series.Symbol, Currency = "USD", Points = converted };
    }

    /// <summary>
    /// The days the chart will plot: every day any held asset has a price for,
    /// bounded by <paramref name="from"/>. Using the union rather than one asset's
    /// calendar means a crypto-only portfolio still gets weekend points, and a
    /// stock-only one does not get empty ones.
    /// </summary>
    public static List<DateOnly> TimelineOf(IEnumerable<SymbolSeries> series, DateOnly from, DateOnly to)
    {
        var dates = new SortedSet<DateOnly>();

        foreach (var s in series)
            foreach (var point in s.Points)
                if (point.Date >= from && point.Date <= to)
                    dates.Add(point.Date);

        return dates.ToList();
    }

    /// <summary>
    /// What the same money would be worth had it gone into one other asset instead.
    ///
    /// Every purchase is matched by a notional purchase of the benchmark on the same
    /// day for the same amount, and sale proceeds are treated as cash from the day of
    /// the sale — exactly as the portfolio's own line treats them. That is what makes
    /// the two comparable.
    ///
    /// The naive version — take the benchmark's return over the window and scale the
    /// starting balance by it — is wrong for any portfolio that was topped up. Money
    /// added last week would be credited with a year of the benchmark's gains, and on
    /// a rising benchmark that alone can decide which line comes out on top.
    /// </summary>
    /// <param name="benchmark">The benchmark's daily closes, in USD.</param>
    /// <returns>One value per timeline day. Days before the first purchase are omitted.</returns>
    public static List<PricePoint> BuildBenchmark(
        IReadOnlyList<PortfolioItem> positions,
        IReadOnlyList<SaleItem> sales,
        IReadOnlyList<PricePoint> benchmark,
        IReadOnlyList<DateOnly> timeline)
    {
        var points = new List<PricePoint>(timeline.Count);

        if (benchmark.Count == 0) return points;

        foreach (var date in timeline)
        {
            var closeToday = CloseOn(benchmark, date);
            if (closeToday is null or <= 0) continue;

            decimal value = 0m;
            var contributed = false;

            foreach (var position in positions)
            {
                var purchased = DateOnly.FromDateTime(position.PurchaseDate);
                if (purchased > date) continue;

                var closeThen = EntryCloseOn(benchmark, purchased);
                if (closeThen <= 0) continue;

                value += position.TotalCost * (closeToday.Value / closeThen);
                contributed = true;
            }

            foreach (var sale in sales)
            {
                var purchased = DateOnly.FromDateTime(sale.PurchaseDate);
                if (purchased > date) continue;

                var closeThen = EntryCloseOn(benchmark, purchased);
                if (closeThen <= 0) continue;

                var sold = DateOnly.FromDateTime(sale.SaleDate);

                if (date >= sold)
                {
                    // Sold on the real portfolio, so sold on the notional one too, and
                    // held as cash after. Letting the benchmark keep compounding past
                    // the sale would compare a position that was closed against one
                    // that never was.
                    var closeAtSale = CloseOn(benchmark, sold);
                    if (closeAtSale is null or <= 0) continue;

                    value += sale.CostBasis * (closeAtSale.Value / closeThen);
                }
                else
                {
                    value += sale.CostBasis * (closeToday.Value / closeThen);
                }

                contributed = true;
            }

            if (contributed) points.Add(new PricePoint(date, value));
        }

        return points;
    }

    /// <summary>
    /// The benchmark level a purchase is measured from.
    ///
    /// Falls back to the earliest close the series has when the purchase predates it.
    /// The alternative — refusing to plot anything — hides the comparison entirely
    /// for a position bought more than a year ago, which is precisely the position
    /// most worth comparing. Doing it this way measures that holding from the start
    /// of the window instead, which is the same window the portfolio's own line is
    /// drawn over, so the two still answer the same question.
    /// </summary>
    private static decimal EntryCloseOn(IReadOnlyList<PricePoint> benchmark, DateOnly purchased)
    {
        var close = CloseOn(benchmark, purchased);

        if (close is > 0) return close.Value;

        return benchmark.Count > 0 ? benchmark[0].Close : 0m;
    }

    /// <summary>
    /// Builds the value and cost series.
    ///
    /// Sold positions matter as much as open ones. Building the chart from today's
    /// holdings alone rewrites the past: sell an asset you held for six months and
    /// those six months redraw as if you never owned it. So a sold lot counts as a
    /// holding up to its sale date, and as cash afterwards — which also stops the
    /// line from cratering on the day of a sale, when nothing was actually lost.
    /// </summary>
    /// <param name="positions">Open portfolio rows.</param>
    /// <param name="sales">Closed trades, kept so history stays truthful.</param>
    /// <param name="usdSeries">Historical closes per symbol, already converted to USD.</param>
    /// <param name="timeline">Days to plot, ascending.</param>
    public static List<HistoryPoint> Build(
        IReadOnlyList<PortfolioItem> positions,
        IReadOnlyList<SaleItem> sales,
        IReadOnlyDictionary<string, SymbolSeries> usdSeries,
        IReadOnlyList<DateOnly> timeline)
    {
        var points = new List<HistoryPoint>(timeline.Count);

        foreach (var date in timeline)
        {
            decimal value = 0m;
            decimal cost = 0m;
            var contributed = false;

            // Cost is only counted for a holding that can also be valued on the day.
            // Counting one side without the other reports the whole cost as a loss on
            // every day the price is missing, which is not a market movement — it is
            // an absent quote. It also distorted every period figure derived from the
            // gap between the two lines.
            foreach (var position in positions)
            {
                var purchased = DateOnly.FromDateTime(position.PurchaseDate);
                if (purchased > date) continue; // not owned yet

                if (position.IsManualPrice)
                {
                    // No history exists for these; held flat at the price the user maintains.
                    cost += position.TotalCost;
                    value += position.ManualPrice * position.Quantity;
                    contributed = true;
                    continue;
                }

                if (!usdSeries.TryGetValue(position.Symbol, out var series)) continue;

                var close = CloseOn(series.Points, date);
                if (close is null) continue; // price unknown this far back

                // TotalCost, not price × quantity: the commission is part of what the
                // lot cost, and it is counted that way everywhere else — including the
                // hand-priced branch above and the live totals this series is compared
                // against. Leaving it out here made the history's cost line sit below
                // the live one by the fees, so every period return started life with a
                // free gain the size of the commission.
                cost += position.TotalCost;
                value += close.Value * position.Quantity;
                contributed = true;
            }

            foreach (var sale in sales)
            {
                var purchased = DateOnly.FromDateTime(sale.PurchaseDate);
                if (purchased > date) continue;

                var sold = DateOnly.FromDateTime(sale.SaleDate);

                if (date >= sold)
                {
                    // Already sold: the money is in hand and no longer moves with the market.
                    cost += sale.CostBasis;
                    value += sale.Proceeds;
                    contributed = true;
                    continue;
                }

                // Still held on this date — price it like any other holding.
                if (!usdSeries.TryGetValue(sale.Symbol, out var series)) continue;

                var close = CloseOn(series.Points, date);
                if (close is null) continue;

                cost += sale.CostBasis;
                value += close.Value * sale.Quantity;
                contributed = true;
            }

            // A day where nothing could be priced is left out rather than drawn as
            // zero, which would show a crash that never happened.
            if (contributed) points.Add(new HistoryPoint(date, value, cost));
        }

        return points;
    }
}
