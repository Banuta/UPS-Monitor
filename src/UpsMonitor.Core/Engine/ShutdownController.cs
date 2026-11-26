using UpsMonitor.Core.Model;

namespace UpsMonitor.Core.Engine;

public interface IShutdownExecutor
{
    Task ExecuteAsync(ShutdownAction action, bool forceCloseApplications, string reason);
}

/// <summary>
/// Decides when to turn the PC off. Pure logic (time is passed in) so it can be unit-tested.
/// Rules: any UPS on battery that meets a policy trigger starts a countdown; mains returning cancels it;
/// a user cancel holds until mains returns.
/// </summary>
public sealed class ShutdownController
{
    private ShutdownPolicy _policy;
    private DateTimeOffset? _deadline;
    private string? _reason;
    private bool _cancelledByUser;
    private bool _executed;

    public ShutdownController(ShutdownPolicy policy) => _policy = policy;

    public void UpdatePolicy(ShutdownPolicy policy) => _policy = policy;

    public ShutdownInfo Info => new()
    {
        Pending = _deadline is not null,
        Deadline = _deadline,
        Reason = _reason,
        CancelledByUser = _cancelledByUser,
        DryRun = _policy.DryRun,
    };

    public sealed record Decision(IReadOnlyList<UpsEvent> Events, bool ExecuteNow, string? Reason);

    public Decision Evaluate(IReadOnlyList<UpsState> ups, DateTimeOffset now)
    {
        var events = new List<UpsEvent>();
        // Only fresh data may turn the PC off: a UPS that stopped answering (or whose data is frozen) keeps its last
        // state on screen, but never triggers a shutdown on its own.
        static bool OnBatt(UpsState u) => u.Power is PowerState.OnBattery or PowerState.BatteryLow;
        var onBattery = ups.Where(u => OnBatt(u) && u.Connection == ConnectionState.Connected).ToList();
        var staleOnBattery = ups.Any(u => OnBatt(u) && u.Connection != ConnectionState.Connected);

        if (onBattery.Count == 0)
        {
            if (_deadline is not null)
                events.Add(new UpsEvent(now, null, UpsEventKind.ShutdownCancelled, staleOnBattery
                    ? "Oprirea PC-ului a fost anulată: UPS-ul nu mai trimite date actuale, starea „pe baterie” nu mai poate fi confirmată."
                    : "Curentul a revenit – oprirea PC-ului a fost anulată."));
            _deadline = null;
            _reason = null;
            _cancelledByUser = false;
            _executed = false;
            return new Decision(events, false, null);
        }

        if (!_policy.Enabled || _cancelledByUser || _executed)
            return new Decision(events, false, null);

        if (_deadline is null)
        {
            var trigger = onBattery.Select(u => FindTrigger(u, now)).FirstOrDefault(t => t is not null);
            if (trigger is not null)
            {
                _reason = trigger;
                _deadline = now.AddSeconds(Math.Max(0, _policy.WarningSeconds));
                var what = _policy.Action == ShutdownAction.Hibernate ? "Hibernarea" : "Oprirea";
                events.Add(new UpsEvent(now, null, UpsEventKind.ShutdownScheduled,
                    $"{what} PC-ului în {_policy.WarningSeconds} s: {trigger}{(_policy.DryRun ? " (mod test)" : "")}"));
            }
        }

        if (_deadline is not null && now >= _deadline)
        {
            var reason = _reason ?? "";
            _executed = true;
            _deadline = null;
            events.Add(new UpsEvent(now, null, UpsEventKind.ShutdownExecuted,
                _policy.DryRun ? $"MOD TEST: PC-ul ar fi fost oprit acum ({reason})" : $"PC-ul se oprește ({reason})"));
            return new Decision(events, !_policy.DryRun, reason);
        }

        return new Decision(events, false, null);
    }

    public UpsEvent? CancelByUser(DateTimeOffset now)
    {
        if (_deadline is null) return null;
        _deadline = null;
        _cancelledByUser = true;
        return new UpsEvent(now, null, UpsEventKind.ShutdownCancelled,
            "Oprirea PC-ului a fost anulată de utilizator (până la revenirea curentului).");
    }

    private string? FindTrigger(UpsState u, DateTimeOffset now)
    {
        if (_policy.OnBatteryLowSignal && (u.Power == PowerState.BatteryLow || u.Reading?.BatteryLow == true))
            return $"{u.DisplayName}: UPS-ul semnalează baterie descărcată";

        if (_policy.BatteryPercentBelow > 0 && u.Battery is { Mode: BatteryMode.Discharging } b && b.Percent < _policy.BatteryPercentBelow)
            return $"{u.DisplayName}: baterie {b.Percent}% (sub {_policy.BatteryPercentBelow}%)";

        if (_policy.OnBatteryMinutes > 0 && u.OnBatterySince is { } since && now - since >= TimeSpan.FromMinutes(_policy.OnBatteryMinutes))
            return $"{u.DisplayName}: pe baterie de {_policy.OnBatteryMinutes} min";

        return null;
    }
}
