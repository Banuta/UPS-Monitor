using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Model;

namespace UpsMonitor.Core.Tests;

public class ShutdownControllerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    private static UpsState Ups(PowerState power, DateTimeOffset? onBatterySince = null, int percent = 100,
        BatteryMode mode = BatteryMode.Discharging, bool lowBit = false) => new()
    {
        Id = "u1",
        DisplayName = "UPS",
        Connection = ConnectionState.Connected,
        Power = power,
        OnBatterySince = onBatterySince,
        Battery = new BatteryEstimate(percent, mode),
        Reading = new UpsReading { OnBattery = power != PowerState.Online, BatteryLow = lowBit },
    };

    private static ShutdownPolicy Policy(int minutes = 5, int percent = 30, bool lowSignal = true, int warn = 60, bool dryRun = false) =>
        new() { OnBatteryMinutes = minutes, BatteryPercentBelow = percent, OnBatteryLowSignal = lowSignal, WarningSeconds = warn, DryRun = dryRun };

    [Fact]
    public void NothingHappensOnMains()
    {
        var c = new ShutdownController(Policy());
        var d = c.Evaluate([Ups(PowerState.Online, mode: BatteryMode.Float)], T0);
        Assert.False(d.ExecuteNow);
        Assert.Empty(d.Events);
        Assert.False(c.Info.Pending);
    }

    [Fact]
    public void ShortOutageDoesNotTrigger()
    {
        var c = new ShutdownController(Policy(minutes: 5));
        var d = c.Evaluate([Ups(PowerState.OnBattery, T0, percent: 90)], T0.AddMinutes(2));
        Assert.False(c.Info.Pending);
        Assert.False(d.ExecuteNow);
    }

    [Fact]
    public void TimeOnBatteryStartsCountdownThenExecutes()
    {
        var c = new ShutdownController(Policy(minutes: 5, warn: 60));
        var ups = Ups(PowerState.OnBattery, T0, percent: 90);

        var d1 = c.Evaluate([ups], T0.AddMinutes(5));
        Assert.True(c.Info.Pending);
        Assert.Contains(d1.Events, e => e.Kind == UpsEventKind.ShutdownScheduled);
        Assert.False(d1.ExecuteNow);

        var d2 = c.Evaluate([ups], T0.AddMinutes(5).AddSeconds(30));
        Assert.False(d2.ExecuteNow);

        var d3 = c.Evaluate([ups], T0.AddMinutes(6));
        Assert.True(d3.ExecuteNow);
        Assert.Contains(d3.Events, e => e.Kind == UpsEventKind.ShutdownExecuted);

        // executes only once
        var d4 = c.Evaluate([ups], T0.AddMinutes(7));
        Assert.False(d4.ExecuteNow);
    }

    [Fact]
    public void LowPercentTriggers()
    {
        var c = new ShutdownController(Policy(minutes: 0, percent: 30));
        c.Evaluate([Ups(PowerState.OnBattery, T0, percent: 25)], T0.AddSeconds(10));
        Assert.True(c.Info.Pending);
        Assert.Contains("25%", c.Info.Reason);
    }

    [Fact]
    public void BatteryLowSignalTriggers()
    {
        var c = new ShutdownController(Policy(minutes: 0, percent: 0, lowSignal: true));
        c.Evaluate([Ups(PowerState.BatteryLow, T0, percent: 60, lowBit: true)], T0.AddSeconds(1));
        Assert.True(c.Info.Pending);
    }

    [Fact]
    public void MainsReturningCancelsCountdown()
    {
        var c = new ShutdownController(Policy(minutes: 1));
        c.Evaluate([Ups(PowerState.OnBattery, T0)], T0.AddMinutes(1));
        Assert.True(c.Info.Pending);

        var d = c.Evaluate([Ups(PowerState.Online, mode: BatteryMode.Charging)], T0.AddMinutes(1).AddSeconds(10));
        Assert.False(c.Info.Pending);
        Assert.Contains(d.Events, e => e.Kind == UpsEventKind.ShutdownCancelled);
    }

    [Fact]
    public void UserCancelHoldsUntilMainsReturns()
    {
        var c = new ShutdownController(Policy(minutes: 1));
        var ups = Ups(PowerState.OnBattery, T0);
        c.Evaluate([ups], T0.AddMinutes(1));
        Assert.NotNull(c.CancelByUser(T0.AddMinutes(1).AddSeconds(5)));
        Assert.False(c.Info.Pending);

        var d = c.Evaluate([ups], T0.AddMinutes(10));
        Assert.False(c.Info.Pending);
        Assert.False(d.ExecuteNow);

        // mains back, then a new outage arms the policy again
        c.Evaluate([Ups(PowerState.Online, mode: BatteryMode.Float)], T0.AddMinutes(11));
        c.Evaluate([Ups(PowerState.OnBattery, T0.AddMinutes(12))], T0.AddMinutes(13));
        Assert.True(c.Info.Pending);
    }

    [Fact]
    public void DryRunNeverExecutes()
    {
        var c = new ShutdownController(Policy(minutes: 1, warn: 0, dryRun: true));
        var ups = Ups(PowerState.OnBattery, T0);
        var d1 = c.Evaluate([ups], T0.AddMinutes(1));   // warning 0 s: scheduled and due in the same evaluation
        var d2 = c.Evaluate([ups], T0.AddMinutes(1).AddSeconds(1));
        Assert.False(d1.ExecuteNow);
        Assert.False(d2.ExecuteNow);
        Assert.Contains(d1.Events.Concat(d2.Events), e => e.Kind == UpsEventKind.ShutdownExecuted && e.Message.Contains("MOD TEST"));
    }

    [Fact]
    public void StaleOrFrozenOnBatteryDataNeverTurnsThePcOff()
    {
        var c = new ShutdownController(Policy(minutes: 5, warn: 0));
        var frozen = Ups(PowerState.OnBattery, T0) with { Connection = ConnectionState.NoResponse };
        var d = c.Evaluate([frozen], T0.AddMinutes(30));
        Assert.False(c.Info.Pending);
        Assert.False(d.ExecuteNow);
    }

    [Fact]
    public void CountdownIsCancelledWhenDataBecomesStale()
    {
        var c = new ShutdownController(Policy(minutes: 1, warn: 60));
        var ups = Ups(PowerState.OnBattery, T0);
        c.Evaluate([ups], T0.AddMinutes(1));
        Assert.True(c.Info.Pending);
        var d = c.Evaluate([ups with { Connection = ConnectionState.NoResponse }], T0.AddMinutes(1).AddSeconds(10));
        Assert.False(c.Info.Pending);
        Assert.Contains(d.Events, e => e.Kind == UpsEventKind.ShutdownCancelled && e.Message.Contains("nu mai trimite date"));
    }

    [Fact]
    public void DisabledPolicyNeverSchedules()
    {
        var c = new ShutdownController(Policy(minutes: 1) with { Enabled = false });
        c.Evaluate([Ups(PowerState.BatteryLow, T0, percent: 1, lowBit: true)], T0.AddMinutes(30));
        Assert.False(c.Info.Pending);
    }
}
