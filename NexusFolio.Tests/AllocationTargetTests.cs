using System;
using System.Collections.Generic;
using System.Linq;
using NexusFolio.Models;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for measuring a portfolio against the plan it was supposed to follow.
///
/// Portfolios drift by doing nothing at all: whatever went up becomes a larger share
/// of the whole, so the thing you were most exposed to quietly becomes the thing you
/// are most exposed to. The figure that matters is the money — "crypto is 8 points
/// over" needs arithmetic before it can be acted on, "$ 340 over" is the trade.
/// </summary>
public class AllocationTargetTests
{
    private static CategoryPerformance Category(string name, decimal value, double share) => new()
    {
        Category = name,
        Value = value,
        Cost = value,
        Share = share,
        AssetCount = 1
    };

    private static Dictionary<string, double> Targets(params (string Category, double Percent)[] targets) =>
        targets.ToDictionary(t => t.Category, t => t.Percent, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void DriftIsReportedInMoneyAsWellAsInPoints()
    {
        // A percentage still has to be turned into an amount before anyone can act on
        // it, and that conversion is the step people skip.
        var rows = AllocationTarget.Build(
            new[] { Category("Crypto", 5800m, 58), Category("Commodities", 4200m, 42) },
            Targets(("Crypto", 50), ("Commodities", 50)));

        var crypto = rows.Single(r => r.Category == "Crypto");

        Assert.Equal(8, crypto.Drift, 3);
        Assert.Equal(800m, Math.Round(crypto.DriftValue, 2));
        Assert.Contains("$ 800.00 above target", crypto.Action);
    }

    [Fact]
    public void AnUnderweightCategoryReadsAsBelowTarget()
    {
        var rows = AllocationTarget.Build(
            new[] { Category("Crypto", 5800m, 58), Category("Commodities", 4200m, 42) },
            Targets(("Crypto", 50), ("Commodities", 50)));

        var commodities = rows.Single(r => r.Category == "Commodities");

        Assert.True(commodities.Drift < 0);
        Assert.Contains("below target", commodities.Action);
    }

    [Fact]
    public void SmallDriftIsNotFlagged()
    {
        // A portfolio moves a point or two on an ordinary day. Flagging that turns
        // the panel permanently amber, which is the same as flagging nothing.
        var rows = AllocationTarget.Build(
            new[] { Category("Crypto", 5100m, 51) },
            Targets(("Crypto", 50)));

        var crypto = Assert.Single(rows);

        Assert.False(crypto.IsOffTarget);
        Assert.Equal("on target", crypto.Action);
    }

    [Fact]
    public void ACategoryWithNoTargetIsNotJudged()
    {
        var rows = AllocationTarget.Build(
            new[] { Category("Crypto", 10000m, 100) },
            Targets());

        var crypto = Assert.Single(rows);

        Assert.False(crypto.HasTarget);
        Assert.False(crypto.IsOffTarget);
        Assert.Equal("—", crypto.TargetFormatted);
        Assert.Equal("no target set", crypto.Action);
    }

    [Fact]
    public void ATargetForSomethingNotHeldStillGetsARow()
    {
        // That is the whole point of having written it down: the plan has not been
        // started, and dropping the row would hide exactly that.
        var rows = AllocationTarget.Build(
            new[] { Category("Crypto", 10000m, 100) },
            Targets(("Crypto", 60), ("Commodities", 40)));

        var commodities = rows.Single(r => r.Category == "Commodities");

        Assert.Equal(0, commodities.Actual);
        Assert.Equal(40, commodities.Target);
        Assert.True(commodities.IsOffTarget);
        Assert.Equal(-4000m, Math.Round(commodities.DriftValue, 2));
    }

    [Fact]
    public void RowsFurthestFromTargetComeFirst()
    {
        var rows = AllocationTarget.Build(
            new[]
            {
                Category("Crypto", 5200m, 52),
                Category("Commodities", 1000m, 10),
                Category("Turkish Stocks", 3800m, 38)
            },
            Targets(("Crypto", 50), ("Commodities", 30), ("Turkish Stocks", 20)));

        // Commodities is 20 points light, Turkish Stocks 18 heavy, Crypto 2 over.
        Assert.Equal("Commodities", rows[0].Category);
        Assert.Equal("Crypto", rows[^1].Category);
    }

    [Fact]
    public void AnEmptyPortfolioDoesNotDivideByZero()
    {
        var rows = AllocationTarget.Build(Array.Empty<CategoryPerformance>(), Targets(("Crypto", 50)));

        var crypto = Assert.Single(rows);

        Assert.Equal(0m, crypto.DriftValue);
        Assert.Equal(0, crypto.Actual);
    }

    // --- Storage -----------------------------------------------------------

    [Fact]
    public void TargetsSurviveBeingWrittenAndReadBack()
    {
        var original = Targets(("Crypto", 40), ("Commodities", 32.5), ("Turkish Stocks", 27.5));

        var restored = AllocationTarget.Parse(AllocationTarget.Format(original));

        Assert.Equal(3, restored.Count);
        Assert.Equal(32.5, restored["Commodities"]);
    }

    [Fact]
    public void TargetsAreStoredInAFixedFormatRegardlessOfMachine()
    {
        // A value written as "32,5" on a Turkish machine must not read back as 325
        // somewhere else — the same rule the rest of the app's formatting follows.
        Assert.Contains("32.5", AllocationTarget.Format(Targets(("Crypto", 32.5))));
    }

    [Fact]
    public void CategoriesWithNoTargetAreNotStored()
    {
        Assert.Equal(string.Empty, AllocationTarget.Format(Targets(("Crypto", 0))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nonsense")]
    [InlineData("Crypto=")]
    [InlineData("=40")]
    [InlineData("Crypto=abc")]
    public void ACorruptedSettingCostsTheFeatureNotTheApp(string? stored)
    {
        Assert.Empty(AllocationTarget.Parse(stored));
    }

    [Fact]
    public void APartlyCorruptedSettingKeepsWhatItCanRead()
    {
        var restored = AllocationTarget.Parse("Crypto=40;broken;Commodities=30");

        Assert.Equal(2, restored.Count);
        Assert.Equal(40, restored["Crypto"]);
    }

    [Fact]
    public void CategoryNamesAreMatchedWithoutRegardToCase()
    {
        var rows = AllocationTarget.Build(
            new[] { Category("Crypto", 10000m, 100) },
            Targets(("crypto", 60)));

        var row = Assert.Single(rows);

        Assert.Equal(60, row.Target);
    }
}
