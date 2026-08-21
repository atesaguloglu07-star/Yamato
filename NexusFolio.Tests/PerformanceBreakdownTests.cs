using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// The point of these figures is that paying money in is not earning it. Most of
/// what is checked here is that a deposit or a sale leaves the reported gain alone.
/// </summary>
public class PerformanceBreakdownTests
{
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    private static HistoryPoint P(DateOnly date, decimal value, decimal cost) => new(date, value, cost);

    private static PeriodReturn Find(IEnumerable<PeriodReturn> periods, string label) =>
        periods.Single(p => p.Label == label);

    // --- The core promise: contributions are not profit ----------------------

    [Fact]
    public void Build_DoesNotCountMoneyPaidInAsProfit()
    {
        // Started with $100 that has not moved a cent. Then $100 more was paid in,
        // so the account is worth $200 — and has earned nothing.
        var history = new[]
        {
            P(D(2026, 8, 1), 100m, 100m),
            P(D(2026, 8, 10), 100m, 100m)
        };

        var periods = PerformanceBreakdown.Build(history, liveValue: 200m, liveCost: 200m,
                                                 now: new DateTime(2026, 8, 15));

        Assert.Equal(0m, Find(periods, "This month").Gain);
        Assert.Equal(0m, Find(periods, "1 year").Gain);
    }

    [Fact]
    public void Build_DoesNotCountASaleAsALoss()
    {
        // Holdings worth $150 that cost $100. Selling the lot banks the $50: value
        // and cost both stay put, because the proceeds replace the holding.
        var history = new[] { P(D(2026, 8, 1), 150m, 100m) };

        var periods = PerformanceBreakdown.Build(history, liveValue: 150m, liveCost: 100m,
                                                 now: new DateTime(2026, 8, 15));

        Assert.Equal(0m, Find(periods, "This month").Gain);
    }

    [Fact]
    public void Build_ReportsAGainThatIsActuallyAGain()
    {
        var history = new[] { P(D(2026, 7, 31), 100m, 100m) };

        // Same money in, now worth $130.
        var periods = PerformanceBreakdown.Build(history, liveValue: 130m, liveCost: 100m,
                                                 now: new DateTime(2026, 8, 15));

        var month = Find(periods, "This month");
        Assert.Equal(30m, month.Gain);
        Assert.Equal(30m, month.Percentage); // against the $100 that was working at the start
    }

    [Fact]
    public void Build_SeparatesAGainFromADepositMadeInTheSameWindow()
    {
        // Month opens at $100 cost / $100 value. During the month $50 is paid in and
        // the holdings gain $20: worth $170, cost $150. The month earned $20.
        var history = new[] { P(D(2026, 7, 31), 100m, 100m) };

        var periods = PerformanceBreakdown.Build(history, liveValue: 170m, liveCost: 150m,
                                                 now: new DateTime(2026, 8, 15));

        Assert.Equal(20m, Find(periods, "This month").Gain);
    }

    // --- The denominator: money added earns, so it has to count -------------

    [Fact]
    public void Build_DividesByTheMoneyThatWasActuallyWorking()
    {
        // The bug this covers, with the shape it had in real data: a portfolio opened
        // small and topped up hard. $20 on the 1st, $100 by the 11th, worth $110 on the
        // 21st — a $10 gain earned mostly by the $80 that arrived halfway through.
        //
        // Dividing by the opening $20 called that 50%. The $80 was in the numerator,
        // because it earned, and missing from the denominator, as though it had never
        // arrived. Weighted by the days each sum stood — ten days at $20, ten at $100 —
        // the money at work averages $60, and $10 on $60 is 16.67%.
        var history = new[]
        {
            P(D(2026, 8, 1), 20m, 20m),
            P(D(2026, 8, 11), 100m, 100m)
        };

        var periods = PerformanceBreakdown.Build(history, liveValue: 110m, liveCost: 100m,
                                                 now: new DateTime(2026, 8, 21));

        var month = Find(periods, "This month");

        Assert.Equal(10m, month.Gain);
        Assert.Equal(16.67m, Math.Round(month.Percentage, 2));
    }

    [Fact]
    public void Build_BarelyCreditsMoneyThatOnlyArrivedYesterday()
    {
        // Same $10 gain, but the top-up landed on the 20th instead of the 11th. The new
        // money was there for one day of twenty, so it barely moves the denominator:
        // nineteen days at $20 and one at $100 averages $24, and the return stays high
        // because the small opening balance is what earned it.
        var history = new[]
        {
            P(D(2026, 8, 1), 20m, 20m),
            P(D(2026, 8, 20), 100m, 100m)
        };

        var periods = PerformanceBreakdown.Build(history, liveValue: 110m, liveCost: 100m,
                                                 now: new DateTime(2026, 8, 21));

        Assert.Equal(41.67m, Math.Round(Find(periods, "This month").Percentage, 2));
    }

    [Fact]
    public void Build_ChargesTheWholeWindowWhenTheMoneyWasThereThroughout()
    {
        // Nothing added: every day of the window is the same $100, so the average is
        // $100 and the percentage is the plain return. The weighting must not distort
        // the ordinary case.
        var history = new[]
        {
            P(D(2026, 7, 31), 100m, 100m),
            P(D(2026, 8, 10), 105m, 100m)
        };

        var periods = PerformanceBreakdown.Build(history, liveValue: 130m, liveCost: 100m,
                                                 now: new DateTime(2026, 8, 21));

        Assert.Equal(30m, Find(periods, "This month").Percentage);
    }

    // --- Window boundaries ---------------------------------------------------

    [Fact]
    public void Build_MeasuresTodayFromTheLastReadingBeforeToday()
    {
        var history = new[]
        {
            P(D(2026, 8, 13), 100m, 100m),
            P(D(2026, 8, 14), 110m, 100m)   // yesterday's close
        };

        var periods = PerformanceBreakdown.Build(history, liveValue: 125m, liveCost: 100m,
                                                 now: new DateTime(2026, 8, 15));

        // 25 of profit now, 10 of it earned before today.
        Assert.Equal(15m, Find(periods, "Today").Gain);
    }

    [Fact]
    public void Build_CountsTheWeekFromMonday()
    {
        // 15 Aug 2026 is a Saturday, so the week opens on Monday the 10th and the
        // baseline is the last reading before it.
        var history = new[]
        {
            P(D(2026, 8, 7), 100m, 100m),    // Friday, the week before
            P(D(2026, 8, 12), 105m, 100m)
        };

        var periods = PerformanceBreakdown.Build(history, liveValue: 120m, liveCost: 100m,
                                                 now: new DateTime(2026, 8, 15));

        Assert.Equal(20m, Find(periods, "This week").Gain);
    }

    // --- Portfolios younger than the window ----------------------------------

    [Fact]
    public void Build_MarksAWindowLongerThanTheHistoryAsPartial()
    {
        var history = new[] { P(D(2026, 8, 12), 100m, 100m) };

        var periods = PerformanceBreakdown.Build(history, liveValue: 110m, liveCost: 100m,
                                                 now: new DateTime(2026, 8, 15));

        var year = Find(periods, "1 year");

        // Three days of history cannot answer for a year. The gain it does know is
        // still reported, labelled with the date it really starts from.
        Assert.True(year.HasData);
        Assert.True(year.IsPartial);
        Assert.Equal(10m, year.Gain);
        Assert.Equal(D(2026, 8, 12), year.From);
        Assert.Contains("Aug 12", year.Note);
    }

    [Fact]
    public void Build_ReportsNothingWhenThereIsNoHistoryAtAll()
    {
        var periods = PerformanceBreakdown.Build(Array.Empty<HistoryPoint>(), 100m, 100m,
                                                 new DateTime(2026, 8, 15));

        Assert.All(periods, p => Assert.False(p.HasData));
        Assert.All(periods, p => Assert.Equal("—", p.GainFormatted));
    }

    [Fact]
    public void Build_CoversEveryWindowTheScreenShows()
    {
        var periods = PerformanceBreakdown.Build(
            new[] { P(D(2026, 8, 1), 100m, 100m) }, 100m, 100m, new DateTime(2026, 8, 15));

        Assert.Equal(
            new[] { "Today", "This week", "This month", "2 months", "3 months", "6 months", "1 year" },
            periods.Select(p => p.Label));
    }

    // --- Presentation --------------------------------------------------------

    [Fact]
    public void PeriodReturn_SignsTheAmountAndColoursIt()
    {
        var history = new[] { P(D(2026, 8, 1), 100m, 100m) };

        var up = Find(PerformanceBreakdown.Build(history, 120m, 100m, new DateTime(2026, 8, 15)), "This month");
        var down = Find(PerformanceBreakdown.Build(history, 90m, 100m, new DateTime(2026, 8, 15)), "This month");

        Assert.Equal("+$ 20.00", up.GainFormatted);
        Assert.Equal("#10B981", up.Color);

        Assert.Equal("-$ 10.00", down.GainFormatted);
        Assert.Equal("#EF4444", down.Color);
    }
}
