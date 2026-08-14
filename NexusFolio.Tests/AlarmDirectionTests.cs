using System.IO;
using System.Linq;
using NexusFolio.Models;
using NexusFolio.Services;
using Xunit;

namespace NexusFolio.Tests;

/// <summary>
/// Tests for which way an alert watches.
///
/// Alerts used to compare upward only — the check was literally
/// <c>if (price &lt; TargetPrice) continue;</c> — so "warn me if gold drops below
/// 130" could not be expressed at all. Half the feature was missing without any
/// error to show for it.
/// </summary>
public class AlarmDirectionTests
{
    private static DatabaseService NewService(TempWorkspace workspace)
    {
        var service = new DatabaseService(Path.Combine(workspace.Root, "portfolio.db"));
        service.InitializeDatabase();
        return service;
    }

    [Theory]
    [InlineData(100, 100, true)]   // exactly at the target counts
    [InlineData(101, 100, true)]
    [InlineData(99, 100, false)]
    public void AnUpwardAlertFiresAtOrAboveTheTarget(decimal price, decimal target, bool expected)
    {
        var alarm = new AlarmItem { TargetPrice = target, TriggerBelow = false };

        Assert.Equal(expected, alarm.IsReached(price));
    }

    [Theory]
    [InlineData(100, 100, true)]
    [InlineData(99, 100, true)]
    [InlineData(101, 100, false)]
    public void ADownwardAlertFiresAtOrBelowTheTarget(decimal price, decimal target, bool expected)
    {
        var alarm = new AlarmItem { TargetPrice = target, TriggerBelow = true };

        Assert.Equal(expected, alarm.IsReached(price));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnUnknownPriceNeverFires(bool below)
    {
        // A missing quote reads as 0, which would otherwise trip every downward alert.
        var alarm = new AlarmItem { TargetPrice = 100m, TriggerBelow = below };

        Assert.False(alarm.IsReached(0m));
    }

    [Fact]
    public void TheDirectionIsDescribedForTheUser()
    {
        var up = new AlarmItem { Symbol = "BTC-USD", TargetPrice = 95000m, TriggerBelow = false };
        var down = new AlarmItem { Symbol = "BTC-USD", TargetPrice = 60000m, TriggerBelow = true };

        Assert.Equal("rises above", up.DirectionLabel);
        Assert.Equal("falls below", down.DirectionLabel);
        Assert.Contains("95,000.00", up.ConditionText);
        Assert.Contains("falls below", down.ConditionText);
        Assert.NotEqual(up.DirectionColor, down.DirectionColor);
    }

    [Fact]
    public void TheDirectionSurvivesARoundTrip()
    {
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddAlarm(new AlarmItem { Symbol = "XAU-GRAM", TargetPrice = 130m, TriggerBelow = true });
        service.AddAlarm(new AlarmItem { Symbol = "BTC-USD", TargetPrice = 95000m, TriggerBelow = false });

        var alarms = service.GetAlarms();

        Assert.True(alarms.Single(a => a.Symbol == "XAU-GRAM").TriggerBelow);
        Assert.False(alarms.Single(a => a.Symbol == "BTC-USD").TriggerBelow);
    }

    [Fact]
    public void AlertsFromBeforeTheOptionExistedStillWatchUpward()
    {
        // Upgrading must not silently invert an alert somebody already set.
        using var workspace = new TempWorkspace();
        var service = NewService(workspace);

        service.AddAlarm(new AlarmItem { Symbol = "BTC-USD", TargetPrice = 95000m });

        Assert.False(Assert.Single(service.GetAlarms()).TriggerBelow);
    }
}
