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
                    cost += position.AveragePrice * position.Quantity;
                    value += position.ManualPrice * position.Quantity;
                    contributed = true;
                    continue;
                }

                if (!usdSeries.TryGetValue(position.Symbol, out var series)) continue;

                var close = CloseOn(series.Points, date);
                if (close is null) continue; // price unknown this far back

                cost += position.AveragePrice * position.Quantity;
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
