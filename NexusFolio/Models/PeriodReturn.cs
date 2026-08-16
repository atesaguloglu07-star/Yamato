using System;
using System.Globalization;

namespace NexusFolio.Models;

/// <summary>
/// What the portfolio actually earned over one window of time, with money paid in
/// and taken out already netted off.
///
/// The distinction this type exists to make: putting $100 into the account is not a
/// $100 gain, and selling a holding is not a loss of its value. Both change how much
/// money is in the portfolio without changing how well it has done. Measuring the
/// gap between value and cost — rather than the change in value — removes them,
/// because a deposit raises both sides by the same amount and cancels out.
/// </summary>
public class PeriodReturn
{
    public string Label { get; init; } = string.Empty;

    /// <summary>Money earned over the window, contributions and withdrawals excluded.</summary>
    public decimal Gain { get; init; }

    public decimal Percentage { get; init; }

    /// <summary>False when there is no history far enough back to measure anything.</summary>
    public bool HasData { get; init; }

    /// <summary>The day the measurement actually starts from.</summary>
    public DateOnly From { get; init; }

    /// <summary>
    /// The portfolio is younger than the window asked for, so this covers only part
    /// of it. Shown rather than hidden: "+$4 over 1 year" would be a lie about a
    /// portfolio that is three days old.
    /// </summary>
    public bool IsPartial { get; init; }

    /// <summary>
    /// Pinned to the invariant culture, like <see cref="PriceFormat"/>: the app reads
    /// in English throughout, so these must not switch to "20,00" and "Ağu" on a
    /// Turkish machine — and pinning them is what makes them testable anywhere.
    /// </summary>
    private static readonly CultureInfo Format = CultureInfo.InvariantCulture;

    public string GainFormatted => !HasData
        ? "—"
        : Gain >= 0
            ? $"+$ {Gain.ToString("N2", Format)}"
            : $"-$ {Math.Abs(Gain).ToString("N2", Format)}";

    public string PercentageFormatted =>
        HasData ? $"{Percentage.ToString("+0.00;-0.00;0.00", Format)}%" : string.Empty;

    public string Color => !HasData ? "#64748B" : Gain >= 0 ? "#10B981" : "#EF4444";

    /// <summary>Names the caveat, when there is one.</summary>
    public string Note => !HasData
        ? "not held this long yet"
        : IsPartial ? $"only since {From.ToString("MMM d", Format)}" : string.Empty;
}
