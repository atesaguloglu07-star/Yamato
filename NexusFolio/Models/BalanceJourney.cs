using System;
using System.Globalization;

namespace NexusFolio.Models;

/// <summary>
/// Where the balance started, where it is now, and what of the difference was
/// actually earned.
///
/// The obvious reading of "I opened with $1,000 and I have $1,600" is a $600 gain,
/// and it is wrong the moment any money is added: pay in $500 and the balance jumps
/// $500 without a single holding having moved. That is not a subtle error — for a
/// portfolio being paid into regularly it is most of the number.
///
/// So the money put in after the opening day is subtracted before the profit is
/// worked out. What is left is the part the holdings themselves produced, which is
/// the only part that answers "is this going well".
///
/// Withdrawals need no separate treatment: selling turns an asset into cash and the
/// cash stays counted in <see cref="Now"/>, so the balance does not fall and nothing
/// has to be added back. Money genuinely spent out of the portfolio is not something
/// the app records at all.
/// </summary>
public class BalanceJourney
{
    /// <summary>What the portfolio was opened with, on its first day.</summary>
    public decimal StartedWith { get; init; }

    public DateOnly? StartedOn { get; init; }

    /// <summary>Everything paid in after that day.</summary>
    public decimal AddedSince { get; init; }

    /// <summary>How many separate payments that was.</summary>
    public int TopUpCount { get; init; }

    /// <summary>What the portfolio is worth today — holdings plus the proceeds of anything sold.</summary>
    public decimal Now { get; init; }

    public bool HasData => StartedOn.HasValue && Baseline > 0;

    /// <summary>
    /// What the balance would read today if nothing had earned a penny: everything
    /// put in, and no more. This is the line the profit is measured from.
    /// </summary>
    public decimal Baseline => StartedWith + AddedSince;

    /// <summary>What the holdings themselves produced.</summary>
    public decimal ProfitLoss => Now - Baseline;

    public decimal Percentage => Baseline > 0 ? ProfitLoss / Baseline * 100m : 0m;

    public bool IsUp => ProfitLoss >= 0;

    public bool HasTopUps => AddedSince > 0;

    // --- Display helpers ---------------------------------------------------

    private static readonly CultureInfo Format = CultureInfo.InvariantCulture;

    public string StartedWithFormatted => Money(StartedWith);
    public string AddedSinceFormatted => Money(AddedSince);
    public string NowFormatted => Money(Now);
    public string BaselineFormatted => Money(Baseline);

    public string ProfitLossFormatted => ProfitLoss >= 0
        ? $"+$ {ProfitLoss.ToString("N2", Format)}"
        : $"-$ {Math.Abs(ProfitLoss).ToString("N2", Format)}";

    public string PercentageFormatted => $"{Percentage.ToString("+0.00;-0.00;0.00", Format)}%";

    public string Color => IsUp ? "#10B981" : "#EF4444";
    public string Arrow => IsUp ? "▲" : "▼";

    public string StartedOnFormatted =>
        StartedOn is { } day ? day.ToString("MMM d, yyyy", Format) : string.Empty;

    public string TopUpSummary => TopUpCount switch
    {
        0 => "nothing added since",
        1 => "1 payment since",
        _ => $"{TopUpCount} payments since"
    };

    /// <summary>
    /// The whole thing in a sentence, including the subtraction — because the
    /// subtraction is the part that is not obvious, and a reader who cannot see why
    /// the profit is smaller than the balance grew will assume the figure is wrong.
    /// </summary>
    public string Verdict
    {
        get
        {
            if (!HasData) return string.Empty;

            var verb = IsUp ? "made" : "lost";
            var amount = Math.Abs(ProfitLoss).ToString("N2", Format);

            if (!HasTopUps)
                return $"You started with {StartedWithFormatted} on {StartedOnFormatted} and have " +
                       $"{NowFormatted} today — {verb} $ {amount} ({PercentageFormatted}).";

            return $"You started with {StartedWithFormatted} on {StartedOnFormatted} and have " +
                   $"{NowFormatted} today. {AddedSinceFormatted} of that is money you added, " +
                   $"which earns nothing by arriving — so the holdings themselves {verb} " +
                   $"$ {amount} ({PercentageFormatted}).";
        }
    }

    private static string Money(decimal value) => $"$ {value.ToString("N2", Format)}";

    /// <summary>
    /// Assembles the journey from the money ledger and today's value.
    ///
    /// Both come from figures already derived elsewhere rather than being recomputed
    /// here, so this can never quietly disagree with the cards beside it.
    /// </summary>
    /// <param name="ledger">What has been paid in and when.</param>
    /// <param name="currentValue">Today's total, priced holdings plus sale proceeds.</param>
    public static BalanceJourney Build(MoneyLedger ledger, decimal currentValue) => new()
    {
        StartedWith = ledger.StartedWith,
        StartedOn = ledger.StartedOn,

        // Everything after the opening day. Taken as a difference rather than by
        // re-summing the flows, so it cannot drift from TotalIn by a rounding step.
        AddedSince = Math.Max(0m, ledger.TotalIn - ledger.StartedWith),
        TopUpCount = ledger.TopUpCount,
        Now = currentValue
    };
}
