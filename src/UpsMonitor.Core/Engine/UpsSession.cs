using System.Security.Cryptography;
using System.Text;
using UpsMonitor.Core.Battery;
using UpsMonitor.Core.Drivers;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Model;
using UpsMonitor.Core.Profiles;

namespace UpsMonitor.Core.Engine;

/// <summary>Owns the connection to one UPS: connects, polls, reconnects, and publishes state changes.</summary>
internal sealed class UpsSession : IAsyncDisposable
{
    private readonly HidDeviceInfo _device;
    private readonly ModelProfile _profile;
    private readonly IUpsDriverFactory _factory;
    private readonly MonitorSettings _settings;
    private readonly Action<UpsState> _onState;
    private readonly Action<UpsEvent> _onEvent;
    private readonly Func<string, bool> _isPresent;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private UpsState _state;

    public UpsSession(HidDeviceInfo device, ModelProfile profile, IUpsDriverFactory factory, MonitorSettings settings,
        Action<UpsState> onState, Action<UpsEvent> onEvent, Func<string, bool> isPresent)
    {
        _device = device;
        _profile = profile;
        _factory = factory;
        _settings = settings;
        _onState = onState;
        _onEvent = onEvent;
        _isPresent = isPresent;
        _state = new UpsState
        {
            Id = MakeId(device),
            DisplayName = profile.DisplayName,
            ProfileId = profile.Id,
            DriverId = factory.DriverId,
            VidPid = device.VidPid,
            Connection = ConnectionState.Connecting,
            Power = PowerState.Unknown,
            LoadMeasured = profile.LoadMeasured,
            TemperatureMeasured = profile.TemperatureMeasured,
        };
    }

    public string Path => _device.Path;
    public string Id => _state.Id;
    public bool Ended { get; private set; }
    /// <summary>The device matched only a generic profile and turned out not to be a UPS: do not retry it.</summary>
    public bool Unsupported { get; private set; }
    public UpsState State => _state;

    public void Start() => _loop ??= Task.Run(() => RunAsync(_cts.Token));

    internal static string MakeId(HidDeviceInfo d)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(d.Path.ToLowerInvariant()));
        return $"{d.VendorId:X4}{d.ProductId:X4}-{Convert.ToHexString(hash, 0, 3)}";
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var everConnected = false;
        string? lastError = null;
        while (!ct.IsCancellationRequested)
        {
            Publish(_state with { Connection = ConnectionState.Connecting });
            var driver = _factory.Create(_device, _profile);
            try
            {
                await driver.ConnectAsync(ct).ConfigureAwait(false);
                Publish(_state with { Connection = ConnectionState.Connected });
                Raise(everConnected ? UpsEventKind.Info : UpsEventKind.Connected,
                    everConnected ? "Legătura cu UPS-ul a fost refăcută." : $"UPS conectat ({_device.VidPid}).");
                everConnected = true;

                await PollAsync(driver, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (NotSupportedException)
            {
                // Matched a generic profile but the device is not a UPS (e.g. another power-related HID device).
                Unsupported = true;
                Ended = true;
                return;   // the finally block disposes the driver
            }
            catch (Exception ex)
            {
                if (ex.Message != lastError) Raise(UpsEventKind.Info, $"Eroare de comunicare: {ex.Message}");
                lastError = ex.Message;
            }
            finally
            {
                await driver.DisposeAsync().ConfigureAwait(false);
            }

            if (ct.IsCancellationRequested) break;
            if (!_isPresent(_device.Path))
            {
                if (everConnected)
                {
                    Publish(_state with { Connection = ConnectionState.Disconnected });
                    Raise(UpsEventKind.Disconnected, "UPS deconectat de la USB.");
                }
                Ended = true;
                return;
            }
            try { await Task.Delay(2000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task PollAsync(IUpsDriver driver, CancellationToken ct)
    {
        UpsRating? rating = _state.Rating;
        for (var i = 0; i < 3 && rating is null && driver.Fault is null; i++)
            rating = await driver.ReadRatingAsync(ct).ConfigureAwait(false);
        if (rating is not null) Publish(_state with { Rating = rating });

        var lastAnswer = DateTimeOffset.Now;
        var noResponseReported = false;
        var iteration = 0;
        while (!ct.IsCancellationRequested && driver.Fault is null)
        {
            var started = DateTimeOffset.Now;
            var reading = await driver.ReadStatusAsync(ct).ConfigureAwait(false);
            var now = DateTimeOffset.Now;

            if (reading is not null)
            {
                lastAnswer = now;
                if (noResponseReported) Raise(UpsEventKind.Info, "UPS-ul răspunde din nou.");
                noResponseReported = false;
                ApplyReading(reading, now);
            }
            else if (!noResponseReported && now - lastAnswer > TimeSpan.FromSeconds(_settings.StaleSeconds))
            {
                noResponseReported = true;
                Publish(_state with { Connection = ConnectionState.NoResponse, StateSince = now });
                Raise(UpsEventKind.NoResponse, $"UPS-ul nu a răspuns de {_settings.StaleSeconds} s.");
            }

            if (_state.Rating is null && ++iteration % 30 == 0 && driver.Fault is null)
            {
                var r = await driver.ReadRatingAsync(ct).ConfigureAwait(false);
                if (r is not null) Publish(_state with { Rating = r });
            }

            var wait = TimeSpan.FromMilliseconds(_profile.PollIntervalMs) - (DateTimeOffset.Now - started);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
        }
    }

    private void ApplyReading(UpsReading r, DateTimeOffset now)
    {
        var allZero = r.InputVoltage == 0 && r.OutputVoltage == 0 && r.BatteryVoltage == 0 && r.Frequency == 0
                      && r.StatusBits.Trim('0').Length == 0 && r.BatteryChargePercent is null;
        var power = allZero ? PowerState.UpsOff
            : r.UpsFault ? PowerState.UpsFault
            : r.BatteryLow ? PowerState.BatteryLow
            : r.OnBattery ? PowerState.OnBattery
            : PowerState.Online;
        var prev = _state.Power;
        var battery = r.BatteryChargePercent is { } reported
            ? new BatteryEstimate((int)Math.Round(reported),
                r.OnBattery ? BatteryMode.Discharging : reported >= 99.5 ? BatteryMode.Float : BatteryMode.Charging,
                Measured: true)
            : BatteryEstimator.Estimate(r.BatteryVoltage, r.OnBattery, _state.Rating?.BatteryVoltage, _profile.Battery);
        var onBatt = power is PowerState.OnBattery or PowerState.BatteryLow || (power == PowerState.UpsFault && r.OnBattery);
        var changed = power != prev || _state.Connection != ConnectionState.Connected;

        Publish(_state with
        {
            Connection = ConnectionState.Connected,
            Power = power,
            Reading = r,
            Battery = battery,
            LastReadingTime = now,
            StateSince = changed ? now : _state.StateSince,
            OnBatterySince = onBatt ? (_state.OnBatterySince ?? now) : null,
        });

        if (power == prev) return;
        switch (power)
        {
            case PowerState.OnBattery when prev is PowerState.Online or PowerState.Unknown:
                Raise(UpsEventKind.PowerFailed, $"Curent picat – UPS pe baterie ({r.BatteryVoltage:0.0} V).");
                break;
            case PowerState.BatteryLow:
                Raise(UpsEventKind.BatteryLow, $"Baterie descărcată ({r.BatteryVoltage:0.0} V).");
                break;
            case PowerState.UpsFault:
                Raise(UpsEventKind.UpsFault, "UPS-ul raportează defect.");
                break;
            case PowerState.UpsOff:
                Raise(UpsEventKind.UpsFault, "UPS-ul este oprit (interfața USB răspunde, dar UPS-ul trimite doar zerouri).");
                break;
            case PowerState.Online when prev is PowerState.OnBattery or PowerState.BatteryLow:
                Raise(UpsEventKind.PowerRestored, $"Curent revenit ({r.InputVoltage:0} V).");
                break;
            case PowerState.Online:
                Raise(UpsEventKind.Info, $"UPS în priză ({r.InputVoltage:0} V).");
                break;
        }
    }

    private void Publish(UpsState s)
    {
        if (s.Connection != _state.Connection && s.StateSince == _state.StateSince)
            s = s with { StateSince = DateTimeOffset.Now };
        _state = s;
        _onState(s);
    }

    private void Raise(UpsEventKind kind, string message) =>
        _onEvent(new UpsEvent(DateTimeOffset.Now, _state.Id, kind, $"{_state.DisplayName}: {message}"));

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch { }
        }
        _cts.Dispose();
    }
}
