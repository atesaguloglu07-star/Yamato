using System;
using System.Linq;
using NexusFolio;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for alerts set as a percentage move rather than a price.
///
/// "Warn me if it drops 5%" is how the thought actually arrives; working out what
/// price that is means looking one up and doing arithmetic, which is where the wrong
/// number gets typed. The alert is still stored as a fixed level — a percentage that
/// re-anchored to the live price every pass could never fire, because the price is
/// always 0% away from itself.
/// </summary>
public class PercentageAlarmTests
{
    [Theory]
    [InlineData(100, 5, true, 95)]
    [InlineData(100, 5, false, 105)]
    [InlineData(105000, 10, true, 94500)]
    [InlineData(2.5, 20, false, 3.0)]
    public void APercentageMoveResolvesToALevel(decimal price, decimal move, bool below, decimal expected)
    {
        Assert.Equal(expected, AddAlarmWindow.TargetFor(price, move, below));
    }

    [Fact]
    public void TheStoredAlertStillFiresOnAFixedLevel()
    {
        // 5% below 100 is 95, and the alert watches 95 from then on — it does not
        // move with the price, or it could never trigger.
        var alarm = new AlarmItem
        {
            Symbol = "BTC-USD",
            TargetPrice = AddAlarmWindow.TargetFor(100m, 5m, below: true),
            TriggerBelow = true,
            BasePrice = 100m
        };

        Assert.False(alarm.IsReached(96m));
        Assert.True(alarm.IsReached(95m));
        Assert.True(alarm.IsReached(90m));
    }

    [Fact]
    public void ThePriceItWasSetFromIsRemembered()
    {
        // So "$ 95.00" still reads as "5% below the $ 100 it was at" weeks later.
        var alarm = new AlarmItem
        {
            Symbol = "BTC-USD",
            TargetPrice = 95m,
            TriggerBelow = true,
            BasePrice = 100m
        };

        Assert.True(alarm.IsPercentage);
        Assert.Equal(-5m, alarm.PercentageMove);
        Assert.Contains("5.0% below $ 100.00", alarm.ConditionText);
    }

    [Fact]
    public void AnAlertSetAsAPlainPriceReadsAsOne()
    {
        var alarm = new AlarmItem { Symbol = "BTC-USD", TargetPrice = 95m, TriggerBelow = true };

        Assert.False(alarm.IsPercentage);
        Assert.Equal(0m, alarm.PercentageMove);
        Assert.Contains("falls below $ 95.00", alarm.ConditionText);
    }

    [Fact]
    public void EveryAlertRecordedBeforeThisExistedBehavesUnchanged()
    {
        // BasePrice defaults to 0, which is what an older database supplies.
        var alarm = new AlarmItem { Symbol = "GC=F", TargetPrice = 4500m, TriggerBelow = false };

        Assert.False(alarm.IsPercentage);
        Assert.True(alarm.IsReached(4600m));
        Assert.False(alarm.IsReached(4400m));
    }

    [Fact]
    public void APercentageAlertSurvivesTheDatabase()
    {
        using var workspace = new TempWorkspace();
        var database = new DatabaseService(workspace.Combine("portfolio.db"));
        database.InitializeDatabase();

        database.AddAlarm(new AlarmItem
        {
            Symbol = "BTC-USD",
            TargetPrice = 94500m,
            TriggerBelow = true,
            BasePrice = 105000m
        });

        var stored = database.GetAlarms().Single();

        Assert.Equal(94500m, stored.TargetPrice);
        Assert.Equal(105000m, stored.BasePrice);
        Assert.True(stored.IsPercentage);
        Assert.True(stored.TriggerBelow);
    }

    [Fact]
    public void APlainPriceAlertStoresNoBasePrice()
    {
        using var workspace = new TempWorkspace();
        var database = new DatabaseService(workspace.Combine("portfolio.db"));
        database.InitializeDatabase();

        database.AddAlarm(new AlarmItem { Symbol = "GC=F", TargetPrice = 4500m });

        Assert.False(database.GetAlarms().Single().IsPercentage);
    }

    [Fact]
    public void AFallOfAHundredPercentWouldPutTheTargetAtZero()
    {
        // Which no price reaches, so the alert would never fire. The dialog refuses
        // it; this pins the arithmetic that makes that the right call.
        Assert.Equal(0m, AddAlarmWindow.TargetFor(100m, 100m, below: true));
        Assert.True(AddAlarmWindow.TargetFor(100m, 150m, below: true) < 0);
    }
}
