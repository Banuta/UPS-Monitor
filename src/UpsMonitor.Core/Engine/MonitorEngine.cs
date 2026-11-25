using UpsMonitor.Core.Detection;
using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Engine;

/// <summary>
/// Finds supported UPS devices, keeps one session per device, applies the shutdown policy,
/// writes the journal and publishes snapshots. Hosted by the Windows service or, without the service, by the tray app.
/// </summary>
public sealed class MonitorEngine : IAsyncDisposable
{
    private readonly ProfileStore _profiles;
    private readonly DriverRegistry _drivers;
    private readonly IShutdownExecutor _executor;
    private readonly IEventJournal? _journal;
    private readonly Func<IReadOnlyList<HidDeviceInfo>> _enumerate;
    private readonly Dictionary<string, UpsSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UpsState> _states = new();
    private readonly Dictionary<string, DateTimeOffset> _lastSample = new();
    private readonly HashSet<string> _ignoredPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _detecting = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _detectFailedAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ShutdownController _shutdown;
    private MonitorSettings _settings;
    private Task? _discovery;
    private Task? _policy;

    public MonitorEngine(ProfileStore profiles, DriverRegistry drivers, MonitorSettings settings,
        IShutdownExecutor executor, IEventJournal? journal = null, Func<IReadOnlyList<HidDeviceInfo>>? enumerate = null)
    {
        _profiles = profiles;
        _drivers = drivers;
        _settings = settings;
        _executor = executor;
        _journal = journal;
        _enumerate = enumerate ?? HidEnumerator.Enumerate;
        _shutdown = new ShutdownController(settings.Shutdown);
    }

    /// <summary>Raised on every state change and once per second (for countdowns). Called on a background thread.</summary>
    public event Action<MonitorSnapshot>? SnapshotChanged;

    /// <summary>Raised for every journal event. Called on a background thread.</summary>
    public event Action<UpsEvent>? EventRaised;

    public MonitorSettings Settings => _settings;

    public MonitorSnapshot Snapshot
    {
        get
        {
            lock (_lock)
            {
                return new MonitorSnapshot
                {
                    Time = DateTimeOffset.Now,
                    Ups = _states.Values.OrderBy(s => s.DisplayName).ThenBy(s => s.Id).ToList(),
                    Shutdown = _shutdown.Info,
                };
            }
        }
    }

    public IReadOnlyList<UpsEvent> RecentEvents(int max) => _journal?.ReadRecentEvents(max) ?? [];

    public void Start()
    {
        _discovery ??= Task.Run(() => DiscoveryLoopAsync(_cts.Token));
        _policy ??= Task.Run(() => PolicyLoopAsync(_cts.Token));
        RaiseEvent(new UpsEvent(DateTimeOffset.Now, null, UpsEventKind.Info, "Monitorizarea UPS a pornit."));
    }

    public void UpdateSettings(MonitorSettings settings)
    {
        lock (_lock)
        {
            _settings = settings;
            _shutdown.UpdatePolicy(settings.Shutdown);
        }
    }

    public void CancelShutdown()
    {
        UpsEvent? e;
        lock (_lock) e = _shutdown.CancelByUser(DateTimeOffset.Now);
        if (e is not null) RaiseEvent(e);
        PublishSnapshot();
    }

    private async Task DiscoveryLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await DiscoverOnceAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RaiseEvent(new UpsEvent(DateTimeOffset.Now, null, UpsEventKind.Info, $"Eroare la căutarea dispozitivelor: {ex.Message}"));
            }
            try { await Task.Delay(_settings.DiscoveryIntervalMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    internal async Task DiscoverOnceAsync()
    {
        var present = _enumerate();
        var presentPaths = present.Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

        List<UpsSession> ended;
        lock (_lock)
        {
            ended = _sessions.Values.Where(s => s.Ended).ToList();
            foreach (var s in ended)
            {
                if (s.Unsupported) _ignoredPaths.Add(s.Path);
                _sessions.Remove(s.Path);
                _states.Remove(s.Id);
                _lastSample.Remove(s.Id);
            }
        }
        foreach (var s in ended) await s.DisposeAsync().ConfigureAwait(false);
        if (ended.Count > 0) PublishSnapshot();

        foreach (var device in present)
        {
            lock (_lock)
            {
                if (_sessions.ContainsKey(device.Path) || _ignoredPaths.Contains(device.Path)) continue;
            }
            var profile = _profiles.Find(device);
            if (profile is null)
            {
                StartAutoDetection(device);
                continue;
            }
            var factory = _drivers.Find(profile.Driver);
            if (factory is null) continue;

            var session = new UpsSession(device, profile, factory, _settings, OnSessionState, RaiseEvent,
                path => _enumerate().Any(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase)));
            lock (_lock)
            {
                _sessions[device.Path] = session;
                _states[session.Id] = session.State;
            }
            session.Start();
        }
    }

    /// <summary>
    /// An unknown device was plugged in: if it may be a UPS, try every protocol (read-only) in the background and,
    /// on success, save a learned profile so the next discovery pass starts monitoring it. No manual setup needed.
    /// </summary>
    private void StartAutoDetection(HidDeviceInfo device)
    {
        if (!_settings.AutoDetectUnknownDevices || !AutoDetector.IsCandidate(device)) return;
        lock (_lock)
        {
            if (_detecting.Contains(device.Path)) return;
            if (_detectFailedAt.TryGetValue(device.Path, out var failed) && DateTimeOffset.Now - failed < TimeSpan.FromMinutes(5)) return;
            _detecting.Add(device.Path);
        }
        RaiseEvent(new UpsEvent(DateTimeOffset.Now, null, UpsEventKind.Info,
            $"Dispozitiv nou {device.VidPid} \"{device.Product}\" – îl identific automat (doar interogări de citire)…"));

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await new AutoDetector(_drivers).DetectAsync(device, _cts.Token).ConfigureAwait(false);
                if (result.Profile is not null)
                {
                    _profiles.AddLearned(result.Profile);
                    RaiseEvent(new UpsEvent(DateTimeOffset.Now, null, UpsEventKind.Connected,
                        $"UPS nou detectat automat: {result.Profile.DisplayName} (driver {result.Profile.Driver}). Profil salvat."));
                    lock (_lock) _detectFailedAt.Remove(device.Path);
                }
                else
                {
                    lock (_lock) _detectFailedAt[device.Path] = DateTimeOffset.Now;
                    RaiseEvent(new UpsEvent(DateTimeOffset.Now, null, UpsEventKind.Info,
                        $"{device.VidPid} \"{device.Product}\" nu răspunde la protocoalele cunoscute ({string.Join("; ", result.Attempts)}). Reîncerc în 5 minute."));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                lock (_lock) _detectFailedAt[device.Path] = DateTimeOffset.Now;
                RaiseEvent(new UpsEvent(DateTimeOffset.Now, null, UpsEventKind.Info, $"Eroare la detectarea automată: {ex.Message}"));
            }
            finally
            {
                lock (_lock) _detecting.Remove(device.Path);
            }
        });
    }

    private async Task PolicyLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var now = DateTimeOffset.Now;
                ShutdownController.Decision decision;
                List<UpsState> toSample = [];
                lock (_lock)
                {
                    decision = _shutdown.Evaluate(_states.Values.ToList(), now);
                    foreach (var s in _states.Values)
                    {
                        if (s.Reading is null || s.Connection != ConnectionState.Connected) continue;
                        if (_lastSample.TryGetValue(s.Id, out var last) && now - last < TimeSpan.FromSeconds(_settings.HistoryIntervalSeconds)) continue;
                        _lastSample[s.Id] = now;
                        toSample.Add(s);
                    }
                }
                foreach (var s in toSample) _journal?.WriteSample(s);
                foreach (var e in decision.Events) RaiseEvent(e);
                if (decision.ExecuteNow)
                {
                    var p = _settings.Shutdown;
                    await _executor.ExecuteAsync(p.Action, p.ForceCloseApplications, decision.Reason ?? "").ConfigureAwait(false);
                }
                PublishSnapshot();
            }
            catch (Exception ex)
            {
                RaiseEvent(new UpsEvent(DateTimeOffset.Now, null, UpsEventKind.Info, $"Eroare internă: {ex.Message}"));
            }
            try { await Task.Delay(1000, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void OnSessionState(UpsState state)
    {
        lock (_lock)
        {
            _states[state.Id] = state;
        }
        PublishSnapshot();
    }

    private void RaiseEvent(UpsEvent e)
    {
        _journal?.WriteEvent(e);
        EventRaised?.Invoke(e);
    }

    private void PublishSnapshot() => SnapshotChanged?.Invoke(Snapshot);

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        foreach (var t in new[] { _discovery, _policy })
        {
            if (t is null) continue;
            try { await t.ConfigureAwait(false); } catch { }
        }
        List<UpsSession> sessions;
        lock (_lock) sessions = _sessions.Values.ToList();
        foreach (var s in sessions) await s.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
