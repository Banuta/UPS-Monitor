using UpsMonitor.Core.Detection;
using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Engine;

/// <summary>
/// Finds supported UPS devices, keeps one session per device, applies the shutdown policy,
/// writes the journal and publishes snapshots. Hosted by the Windows service or, without the service, by the tray app.
///
/// Discovery: a full scan at start, then Windows plug-and-play notifications trigger an immediate re-scan when a
/// USB HID device is plugged in or removed (with a slower periodic scan as a safety net). Unknown devices that may be
/// a UPS are identified automatically (read-only queries); if that fails they are listed as unrecognized and a
/// diagnostic report is saved. The application never needs to be rebuilt or reinstalled for a new device.
/// </summary>
public sealed class MonitorEngine : IAsyncDisposable
{
    private readonly ProfileStore _profiles;
    private readonly DriverRegistry _drivers;
    private readonly IShutdownExecutor _executor;
    private readonly IEventJournal? _journal;
    private readonly string? _diagnosticsDir;
    private readonly Func<IReadOnlyList<HidDeviceInfo>> _enumerate;
    private readonly bool _useHotplug;
    private readonly Dictionary<string, UpsSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UpsState> _states = new();
    private readonly Dictionary<string, UnknownDevice> _unknown = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reported = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _lastSample = new();
    private readonly HashSet<string> _ignoredPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _detecting = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _detectFailedAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ShutdownController _shutdown;
    private HidHotplugWatcher? _watcher;
    private MonitorSettings _settings;
    private Task? _discovery;
    private Task? _policy;

    public MonitorEngine(ProfileStore profiles, DriverRegistry drivers, MonitorSettings settings,
        IShutdownExecutor executor, IEventJournal? journal = null, Func<IReadOnlyList<HidDeviceInfo>>? enumerate = null,
        string? diagnosticsDir = null, bool useHotplug = true)
    {
        _profiles = profiles;
        _drivers = drivers;
        _settings = settings;
        _executor = executor;
        _journal = journal;
        _enumerate = enumerate ?? HidEnumerator.Enumerate;
        _diagnosticsDir = diagnosticsDir;
        _useHotplug = useHotplug;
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
                    UnknownDevices = _unknown.Values.OrderBy(u => u.Since).ToList(),
                    Shutdown = _shutdown.Info,
                    HotplugActive = _watcher?.IsActive == true,
                };
            }
        }
    }

    public IReadOnlyList<UpsEvent> RecentEvents(int max) => _journal?.ReadRecentEvents(max) ?? [];

    public void Start()
    {
        if (_useHotplug && _watcher is null)
        {
            _watcher = new HidHotplugWatcher();
            _watcher.Changed += OnHotplug;
        }
        _discovery ??= Task.Run(() => DiscoveryLoopAsync(_cts.Token));
        _policy ??= Task.Run(() => PolicyLoopAsync(_cts.Token));
        RaiseEvent(new UpsEvent(DateTimeOffset.Now, null, UpsEventKind.Info,
            _watcher?.IsActive == true
                ? "Monitorizarea UPS a pornit (scanare inițială + detectare instantă la conectarea/deconectarea USB)."
                : "Monitorizarea UPS a pornit (scanare periodică; notificările USB nu sunt disponibile)."));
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

    /// <summary>Sends a state-changing command to one UPS (explicit, confirmed user action only).</summary>
    public async Task<UpsCommandResult> ExecuteCommandAsync(string upsId, UpsCommand command, CancellationToken ct)
    {
        UpsSession? session;
        lock (_lock) session = _sessions.Values.FirstOrDefault(s => string.Equals(s.Id, upsId, StringComparison.OrdinalIgnoreCase));
        return session is null
            ? new UpsCommandResult(false, "UPS-ul nu mai este conectat.")
            : await session.ExecuteAsync(command, ct).ConfigureAwait(false);
    }

    /// <summary>Windows reported a HID interface arrival/removal: react immediately.</summary>
    private void OnHotplug(bool arrival, string? path)
    {
        if (!arrival && path is not null)
        {
            UpsSession? session;
            lock (_lock)
            {
                _sessions.TryGetValue(path, out session);
                _unknown.Remove(path);
                _detectFailedAt.Remove(path);
                _ignoredPaths.Remove(path);
            }
            session?.NotifyRemoved();
        }
        _wake.Release();
        if (arrival)
        {
            // Some devices are not openable for a moment after arrival: scan again shortly after.
            _ = Task.Delay(1500).ContinueWith(_ => { try { _wake.Release(); } catch (ObjectDisposedException) { } });
        }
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
            // With notifications the periodic scan is only a safety net.
            var interval = _watcher?.IsActive == true ? Math.Max(15000, _settings.DiscoveryIntervalMs) : _settings.DiscoveryIntervalMs;
            try { await _wake.WaitAsync(interval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            while (_wake.CurrentCount > 0) _wake.Wait(0);   // coalesce bursts of notifications
        }
    }

    internal async Task DiscoverOnceAsync()
    {
        var present = _enumerate();
        var presentPaths = present.Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

        List<UpsSession> ended;
        var changed = false;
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
            foreach (var gone in _unknown.Keys.Where(p => !presentPaths.Contains(p)).ToList())
            {
                _unknown.Remove(gone);
                changed = true;
            }
            foreach (var gone in _sessions.Values.Where(s => !presentPaths.Contains(s.Path)).ToList())
                gone.NotifyRemoved();   // removal missed by notifications: the session ends on its own
        }
        foreach (var s in ended) await s.DisposeAsync().ConfigureAwait(false);
        if (ended.Count > 0 || changed) PublishSnapshot();

        foreach (var device in present)
        {
            lock (_lock)
            {
                if (_sessions.ContainsKey(device.Path) || _ignoredPaths.Contains(device.Path)) continue;
            }
            var profile = _profiles.Find(device);
            if (profile is null)
            {
                HandleUnknown(device);
                continue;
            }
            var factory = _drivers.Find(profile.Driver);
            if (factory is null)
            {
                MarkUnrecognized(device, [$"profilul {profile.Id} cere driverul '{profile.Driver}', care nu există în această versiune"]);
                continue;
            }

            var session = new UpsSession(device, profile, factory, _settings, OnSessionState, RaiseEvent,
                path => _enumerate().Any(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase)),
                rating => _profiles.FindVariant(device, profile.Driver, rating));
            lock (_lock)
            {
                _sessions[device.Path] = session;
                _states[session.Id] = session.State;
                _unknown.Remove(device.Path);
            }
            session.Start();
            PublishSnapshot();
        }
    }

    /// <summary>
    /// A device without a profile: if it may be a UPS, identify it automatically (read-only queries) in the background.
    /// On success a learned profile is saved and the next scan starts monitoring it; otherwise it is listed as
    /// unrecognized with a diagnostic report. Devices that cannot be a UPS (mouse, keyboard…) are ignored.
    /// </summary>
    private void HandleUnknown(HidDeviceInfo device)
    {
        if (!AutoDetector.IsCandidate(device)) return;
        if (!_settings.AutoDetectUnknownDevices)
        {
            MarkUnrecognized(device, ["detectarea automată este dezactivată în setări"]);
            return;
        }
        lock (_lock)
        {
            if (_detecting.Contains(device.Path)) return;
            if (_detectFailedAt.TryGetValue(device.Path, out var failed) && DateTimeOffset.Now - failed < TimeSpan.FromMinutes(5)) return;
            _detecting.Add(device.Path);
            if (!_unknown.ContainsKey(device.Path)) _unknown[device.Path] = ToUnknown(device, "identifying", [], null);
        }
        PublishSnapshot();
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
                    lock (_lock)
                    {
                        _detectFailedAt.Remove(device.Path);
                        _unknown.Remove(device.Path);
                    }
                    RaiseEvent(new UpsEvent(DateTimeOffset.Now, null, UpsEventKind.Connected,
                        $"UPS nou detectat automat: {result.Profile.DisplayName} (driver {result.Profile.Driver}). Profil salvat – recunoscut parțial, model neconfirmat."));
                    _wake.Release();   // start monitoring it right away
                }
                else
                {
                    lock (_lock) _detectFailedAt[device.Path] = DateTimeOffset.Now;
                    MarkUnrecognized(device, result.Attempts);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                lock (_lock) _detectFailedAt[device.Path] = DateTimeOffset.Now;
                MarkUnrecognized(device, [$"eroare la detectare: {ex.Message}"]);
            }
            finally
            {
                lock (_lock) _detecting.Remove(device.Path);
            }
        });
    }

    private void MarkUnrecognized(HidDeviceInfo device, IReadOnlyList<string> attempts)
    {
        bool firstTime;
        lock (_lock) firstTime = _reported.Add(device.Path);

        string? reportPath = null;
        if (firstTime && _diagnosticsDir is not null)
            reportPath = DiagnosticReport.Save(DiagnosticReport.Collect(device, attempts), _diagnosticsDir);

        lock (_lock)
        {
            var previousReport = _unknown.TryGetValue(device.Path, out var prev) ? prev.ReportPath : null;
            _unknown[device.Path] = ToUnknown(device, "unrecognized", attempts, reportPath ?? previousReport);
        }
        PublishSnapshot();
        if (firstTime)
        {
            RaiseEvent(new UpsEvent(DateTimeOffset.Now, null, UpsEventKind.Info,
                $"NERECUNOSCUT: {device.VidPid} \"{device.Product}\" – niciun protocol cunoscut nu răspunde ({string.Join("; ", attempts)})." +
                (reportPath is null ? "" : $" Raport de diagnostic: {reportPath}")));
        }
    }

    private static UnknownDevice ToUnknown(HidDeviceInfo d, string status, IReadOnlyList<string> attempts, string? report) => new()
    {
        Path = d.Path,
        VidPid = d.VidPid,
        Product = d.Product,
        Manufacturer = d.Manufacturer,
        SerialNumber = d.SerialNumber,
        UsagePage = d.UsagePage,
        InstanceId = d.InstanceId,
        Status = status,
        Attempts = attempts,
        ReportPath = report,
    };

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
        _watcher?.Dispose();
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
        _wake.Dispose();
    }
}
