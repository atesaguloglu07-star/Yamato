using System;
using System.Collections.Generic;

namespace NexusFolio.Models;

/// <summary>One day's closing price for a symbol.</summary>
public readonly record struct PricePoint(DateOnly Date, decimal Close);

/// <summary>
/// One dividend, per unit held, in the currency the asset trades in.
///
/// The date is the ex-dividend date, which is what decides entitlement: someone who
/// bought the day after it is not owed this payment, however soon after it settled.
/// </summary>
public readonly record struct DividendPayment(DateOnly Date, decimal AmountPerUnit, string Currency);

/// <summary>
/// A symbol's daily closes, oldest first, in the currency the symbol trades in.
/// </summary>
public class SymbolSeries
{
    public string Symbol { get; init; } = string.Empty;

    /// <summary>Currency of <see cref="Points"/>. "USD" means no conversion is needed.</summary>
    public string Currency { get; init; } = "USD";

    public IReadOnlyList<PricePoint> Points { get; init; } = Array.Empty<PricePoint>();
}

/// <summary>Portfolio value and cost basis on a single day, both in USD.</summary>
public readonly record struct HistoryPoint(DateOnly Date, decimal Value, decimal Cost)
{
    public decimal ProfitLoss => Value - Cost;
    public decimal ProfitLossPercentage => Cost > 0 ? (Value - Cost) / Cost * 100 : 0;
}

/// <summary>How far back the performance chart looks.</summary>
public enum HistoryRange
{
    OneMonth,
    ThreeMonths,
    OneYear
}

public static class HistoryRangeExtensions
{
    public static int Days(this HistoryRange range) => range switch
    {
        HistoryRange.OneMonth => 30,
        HistoryRange.ThreeMonths => 90,
        _ => 365
    };

    /// <summary>The range parameter the chart endpoint expects.</summary>
    public static string YahooRange(this HistoryRange range) => range switch
    {
        HistoryRange.OneMonth => "1mo",
        HistoryRange.ThreeMonths => "3mo",
        _ => "1y"
    };

    public static string Label(this HistoryRange range) => range switch
    {
        HistoryRange.OneMonth => "1M",
        HistoryRange.ThreeMonths => "3M",
        _ => "1Y"
    };
}
