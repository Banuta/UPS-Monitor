using UpsMonitor.Core.Engine;
using UpsMonitor.Core.Ipc;
using UpsMonitor.Core.Model;

namespace UpsMonitor.Tray;

/// <summary>Tray icon, notifications and the link between the data source and the windows.</summary>
internal sealed class TrayAppContext : ApplicationContext
{
    private readonly NotifyIcon _tray;
    private readonly MainForm _main;
    private readonly ToolStripMenuItem _cancelItem;
    private ShutdownWarningForm? _warning;
    private IMonitorSource? _source;
    private MonitorSnapshot? _last;
    private Ui.Overall? _lastOverall;
    private int? _lastPercent;
    private bool _exiting;

    public TrayAppContext(bool showWindow)
    {
        _main = new MainForm();
        _ = _main.Handle;   // create the handle so BeginInvoke works before the window is shown
        _main.CancelShutdownRequested += CancelShutdown;
        _main.CommandHandler = (id, command) => _source?.SendCommandAsync(id, command)
            ?? Task.FromResult(new UpsCommandResult(false, "Nu există legătură cu monitorul UPS."));

        _cancelItem = new ToolStripMenuItem("Anulează oprirea PC-ului", null, (_, _) => CancelShutdown()) { Enabled = false };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Deschide UPS Monitor", null, (_, _) => ShowMain());
        menu.Items.Add(_cancelItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Ieșire", null, (_, _) => Exit());

        _tray = new NotifyIcon
        {
            Icon = Ui.MakeIcon(Ui.Gray, 100),
            Text = "UPS Monitor – pornire",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => ShowMain();

        if (showWindow) ShowMain();
        _ = ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        var failures = 0;
        while (!_exiting)
        {
            var client = await PipeClient.TryConnectAsync(TimeSpan.FromSeconds(1.5), CancellationToken.None);
            if (client is not null)
            {
                Attach(new ServiceMonitorSource(client));
                return;
            }
            // No service: after the first attempt (startup) run the monitor ourselves.
            if (++failures >= 1 && _source is null)
            {
                Attach(new EmbeddedMonitorSource());
                return;
            }
            await Task.Delay(3000);
        }
    }

    private void Attach(IMonitorSource source)
    {
        _source = source;
        source.SnapshotReceived += s => Ui_(() => OnSnapshot(s));
        source.EventReceived += e => Ui_(() => OnEvent(e));
        source.EventsReceived += list => Ui_(() => _main.SetEvents(list));
        source.Lost += () => Ui_(OnSourceLost);
        Ui_(() => _main.SetMode(source.ModeDescription, source.DataDirectory));
        source.Start();
    }

    private async void OnSourceLost()
    {
        var old = _source;
        _source = null;
        _main.SetMode("Legătura cu serviciul s-a întrerupt – reconectare…", "");
        if (old is not null) await old.DisposeAsync();
        await Task.Delay(2000);
        _ = ConnectAsync();
    }

    private void OnSnapshot(MonitorSnapshot s)
    {
        _last = s;
        _main.ShowSnapshot(s);

        var overall = Ui.Evaluate(s);
        var percent = s.Ups.Select(u => u.Battery?.Percent).Where(p => p.HasValue).Select(p => p!.Value).DefaultIfEmpty(100).Min();
        if (overall != _lastOverall || percent / 10 != _lastPercent / 10)
        {
            var old = _tray.Icon;
            _tray.Icon = Ui.MakeIcon(Ui.ColorOf(overall), overall == Ui.Overall.NoUps ? null : percent);
            _main.Icon = _tray.Icon;
            old?.Dispose();
            _lastOverall = overall;
            _lastPercent = percent;
        }
        _tray.Text = TrayText(s, overall, percent);

        var sd = s.Shutdown;
        _cancelItem.Enabled = sd.Pending;
        if (sd.Pending)
        {
            if (_warning is null || _warning.IsDisposed)
            {
                _warning = new ShutdownWarningForm();
                _warning.CancelRequested += CancelShutdown;
                _warning.Show();
            }
            _warning.UpdateInfo(sd);
        }
        else if (_warning is { IsDisposed: false })
        {
            _warning.Close();
            _warning = null;
        }
    }

    private static string TrayText(MonitorSnapshot s, Ui.Overall overall, int percent)
    {
        var text = overall switch
        {
            Ui.Overall.NoUps => "UPS Monitor – niciun UPS detectat",
            Ui.Overall.Online => $"UPS în priză – baterie {percent}%",
            Ui.Overall.OnBattery => $"PE BATERIE – {percent}%",
            Ui.Overall.BatteryLow => $"BATERIE DESCĂRCATĂ – {percent}%",
            Ui.Overall.Fault => "DEFECT UPS",
            Ui.Overall.Off => "UPS-ul nu trimite date",
            _ => "UPS nu răspunde",
        };
        if (s.Shutdown.Pending) text = "OPRIRE PROGRAMATĂ – " + text;
        return text.Length > 127 ? text[..127] : text;   // NotifyIcon limit
    }

    private void OnEvent(UpsEvent e)
    {
        _main.AddEvent(e);
        var (icon, show) = e.Kind switch
        {
            UpsEventKind.PowerFailed or UpsEventKind.BatteryLow or UpsEventKind.ShutdownScheduled => (ToolTipIcon.Warning, true),
            UpsEventKind.UpsFault or UpsEventKind.ShutdownExecuted => (ToolTipIcon.Error, true),
            UpsEventKind.PowerRestored or UpsEventKind.Connected or UpsEventKind.Disconnected
                or UpsEventKind.NoResponse or UpsEventKind.ShutdownCancelled => (ToolTipIcon.Info, true),
            _ => (ToolTipIcon.None, false),
        };
        if (show) _tray.ShowBalloonTip(5000, "UPS Monitor", e.Message, icon);
    }

    private async void CancelShutdown()
    {
        if (_source is not null) await _source.CancelShutdownAsync();
    }

    private void ShowMain()
    {
        if (_last is not null) _main.ShowSnapshot(_last);
        _main.Show();
        if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
        _main.Activate();
    }

    private async void Exit()
    {
        _exiting = true;
        _tray.Visible = false;
        if (_source is not null) await _source.DisposeAsync();
        _main.AllowClose = true;
        _main.Close();
        _tray.Dispose();
        ExitThread();
    }

    private void Ui_(Action action)
    {
        if (_main.IsDisposed) return;
        try
        {
            if (_main.InvokeRequired) _main.BeginInvoke(action);
            else action();
        }
        catch (InvalidOperationException) { }
    }
}
