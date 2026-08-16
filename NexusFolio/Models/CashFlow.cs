using System;
using System.Collections.Generic;
using System.Globalization;

namespace NexusFolio.Models;

/// <summary>Money moving into or out of the portfolio on one day.</summary>
public readonly record struct CashFlow(DateOnly Date, decimal Amount, bool IsDeposit)
{
    /// <summary>Invariant, for the reason given on <see cref="PriceFormat"/>.</summary>
    private static readonly CultureInfo Format = CultureInfo.InvariantCulture;

    public string DateFormatted => Date.ToString("MMM d, yyyy", Format);

    public string AmountFormatted => IsDeposit
        ? $"+ $ {Amount.ToString("N2", Format)}"
        : $"- $ {Amount.ToString("N2", Format)}";

    /// <summary>
    /// Blue for money in, amber for money out. Deliberately not the green and red
    /// used for profit and loss: paying money in is neither, and colouring a deposit
    /// green is exactly the confusion these figures exist to clear up.
    /// </summary>
    public string Color => IsDeposit ? "#60A5FA" : "#FBBF24";

    public string Description => IsDeposit ? "paid in" : "taken out (sale proceeds)";
}

/// <summary>
/// Every payment into and out of the portfolio, and what it started with.
///
/// None of this is profit. It is kept apart from the return figures on purpose:
/// what you put in and what it earned are two different questions, and adding them
/// together is what makes a portfolio look like it is doing better than it is.
/// </summary>
public class MoneyLedger
{
    public IReadOnlyList<CashFlow> Flows { get; init; } = Array.Empty<CashFlow>();

    /// <summary>Everything ever paid in, at what it cost.</summary>
    public decimal TotalIn { get; init; }

    /// <summary>Everything taken back out, from sale proceeds.</summary>
    public decimal TotalOut { get; init; }

    /// <summary>What is still in: paid in less taken out.</summary>
    public decimal NetInvested => TotalIn - TotalOut;

    public DateOnly? StartedOn { get; init; }

    /// <summary>The first day's payment — what the portfolio was opened with.</summary>
    public decimal StartedWith { get; init; }

    public bool HasFlows => Flows.Count > 0;

    /// <summary>How many payments in there have been after the opening one.</summary>
    public int TopUpCount { get; init; }

    private static readonly CultureInfo Format = CultureInfo.InvariantCulture;

    public string StartedSummary => StartedOn is { } day
        ? $"Started {day.ToString("MMM d, yyyy", Format)} with $ {StartedWith.ToString("N2", Format)}"
        : "Nothing paid in yet";

    public string TopUpSummary => TopUpCount switch
    {
        0 => "no further payments in",
        1 => "1 further payment in",
        _ => $"{TopUpCount} further payments in"
    };

    public string TotalInFormatted => $"$ {TotalIn.ToString("N2", Format)}";
    public string TotalOutFormatted => $"$ {TotalOut.ToString("N2", Format)}";
    public string NetInvestedFormatted => $"$ {NetInvested.ToString("N2", Format)}";
}
