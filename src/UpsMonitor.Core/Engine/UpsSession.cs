using System.Globalization;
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
    private readonly ModelProfile _interfaceProfile;
    private ModelProfile _profile;
    private readonly IUpsDriverFactory _factory;
    private readonly MonitorSettings _settings;
    private readonly Action<UpsState> _onState;
    private readonly Action<UpsEvent> _onEvent;
    private readonly Func<string, bool> _isPresent;
    private readonly Func<UpsRating, ModelProfile?>? _findVariant;
    private DeviceOverride? _override;
    private readonly bool _idHasSerial;
    private Protocol.MegatecParser.UpsInfo? _info;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private UpsState _state;

    public UpsSession(HidDeviceInfo device, ModelProfile profile, IUpsDriverFactory factory, MonitorSettings settings,
        Action<UpsState> onState, Action<UpsEvent> onEvent, Func<string, bool> isPresent,
        Func<UpsRating, ModelProfile?>? findVariant = null)
    {
        _device = device;
        _interfaceProfile = profile;
        _factory = factory;
        _settings = settings;
        _onState = onState;
        _onEvent = onEvent;
        _isPresent = isPresent;
        _findVariant = findVariant;
        var id = MakeId(device);
        _idHasSerial = !string.IsNullOrWhiteSpace(device.SerialNumber);
        // Settings are matched by serial number now, or by the board fingerprint once firmware/rating are read
        // (never by USB port: another UPS on the same port must not inherit them).
        _override = _idHasSerial ? settings.FindDevice(id) : null;
        _profile = ApplyOverride(profile, _override);
        var (recognition, note) = DescribeRecognition(profile, variant: null, _override);
        _state = new UpsState
        {
            Id = id,
            DisplayName = BuildDisplayName(_profile, device, rating: null, _override),
            ProfileId = profile.Id,
            DriverId = factory.DriverId,
            VidPid = device.VidPid,
            Product = device.Product,
            Manufacturer = device.Manufacturer,
            SerialNumber = device.SerialNumber,
            Recognition = recognition,
            RecognitionNote = note,
            Connection = ConnectionState.Connecting,
            Power = PowerState.Unknown,
            LoadMeasured = _profile.LoadMeasured,
            TemperatureMeasured = _profile.TemperatureMeasured,
            RatingIsGeneric = profile.RatingIsGeneric,
        };
    }

    /// <summary>Settings entered for this specific UPS (settings.json → devices) win over any profile.</summary>
    internal static ModelProfile ApplyOverride(ModelProfile p, DeviceOverride? o) => o is null ? p : p with
    {
        Battery = o.BatteryNominalVoltage is > 0 ? p.Battery with { NominalVoltage = o.BatteryNominalVoltage.Value } : p.Battery,
        LoadMeasured = o.LoadMeasured ?? p.LoadMeasured,
        TemperatureMeasured = o.TemperatureMeasured ?? p.TemperatureMeasured,
    };

    /// <summary>A catalog model variant refines the interface profile (name, battery, which values are real).</summary>
    internal static ModelProfile MergeVariant(ModelProfile interfaceProfile, ModelProfile variant) => interfaceProfile with
    {
        Id = variant.Id,
        DisplayName = variant.DisplayName,
        Battery = variant.Battery,
        LoadMeasured = variant.LoadMeasured,
        TemperatureMeasured = variant.TemperatureMeasured,
        FrozenAfterSeconds = variant.FrozenAfterSeconds > 0 ? variant.FrozenAfterSeconds : interfaceProfile.FrozenAfterSeconds,
        Notes = variant.Notes ?? interfaceProfile.Notes,
        IsInterfaceProfile = false,
        Rating = variant.Rating,
    };

    /// <summary>
    /// Name shown for a UPS. For interface profiles it is built only from what the UPS reported (nominal VA, battery),
    /// because the USB chip alone does not tell the model.
    /// </summary>
    internal static string BuildDisplayName(ModelProfile p, HidDeviceInfo d, UpsRating? rating, DeviceOverride? o)
    {
        if (!string.IsNullOrWhiteSpace(o?.DisplayName)) return o.DisplayName!;
        if (!p.IsInterfaceProfile) return p.DisplayName;

        var iface = p.Driver switch
        {
            MegatecRichcommHidDriver.Id => "interfață Richcomm USB",
            MegatecStringDescriptorDriver.Id => string.IsNullOrWhiteSpace(d.Product) ? "interfață USB Megatec" : $"interfață {d.Product!.Trim()}",
            HidPowerDeviceDriver.Id => string.IsNullOrWhiteSpace(d.Product) ? "HID Power Device" : d.Product!.Trim(),
            _ => $"USB {d.VidPid}",
        };
        // A board whose nominal current does not match the real power must not be used to derive the VA.
        var parts = new List<string>();
        if (!p.RatingIsGeneric && rating is { Voltage: > 0, Current: > 0 } r)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{(int)(Math.Round(r.Voltage * r.Current / 50.0) * 50)} VA"));
        var battery = o?.BatteryNominalVoltage is > 0 ? o.BatteryNominalVoltage.Value
            : rating is { BatteryVoltage: > 0 } rb ? rb.BatteryVoltage
            : (double?)null;
        if (battery is { } bv)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"baterie {bv:0.##} V") + (o?.BatteryNominalVoltage is > 0 ? " (setat manual)" : ""));
        return parts.Count == 0 ? $"UPS ({iface})" : $"UPS {string.Join(" · ", parts)} ({iface})";
    }

    /// <summary>
    /// Nominal battery voltage used for the per-cell conversion and the charge estimate, with its source:
    /// per-device setting, then a trusted rating, then inferred from the measured voltage, then the profile.
    /// </summary>
    internal static (double Voltage, string Source) EffectiveBatteryNominal(ModelProfile p, DeviceOverride? o, UpsRating? rating, UpsReading? reading)
    {
        if (o?.BatteryNominalVoltage is > 0) return (o.BatteryNominalVoltage.Value, "setat manual pentru acest UPS");
        // Battery voltage from F was correct on every tested board (also Richcomm, whose current is not), so it is used.
        if (rating is { BatteryVoltage: > 0 } r) return (r.BatteryVoltage, "raportat de UPS");
        if (!p.IsInterfaceProfile) return (p.Battery.NominalVoltage, "din catalog");
        if (reading?.BatteryVoltage is >= 3.0 && reading.BatteryCellVoltage is null)
            return (Detection.AutoDetector.InferBatteryNominal(null, reading), "dedus din tensiunea măsurată");
        return (p.Battery.NominalVoltage, "presupus (implicit 12 V) – setează-l per dispozitiv dacă diferă");
    }

    public string Path => _device.Path;
    public string Id => _state.Id;
    public bool Ended { get; private set; }
    /// <summary>The device matched only a generic profile and turned out not to be a UPS: do not retry it.</summary>
    public bool Unsupported { get; private set; }
    public UpsState State => _state;

    public void Start() => _loop ??= Task.Run(() => RunAsync(_cts.Token));

    /// <summary>Stable identity: VID:PID + serial number when the device has one, otherwise the interface path.</summary>
    internal static string MakeId(HidDeviceInfo d)
    {
        if (!string.IsNullOrWhiteSpace(d.SerialNumber))
        {
            var serial = new string(d.SerialNumber.Where(char.IsLetterOrDigit).ToArray());
            if (serial.Length > 0) return $"{d.VendorId:X4}{d.ProductId:X4}-{serial}";
        }
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(d.Path.ToLowerInvariant()));
        return $"{d.VendorId:X4}{d.ProductId:X4}-{Convert.ToHexString(hash, 0, 3)}";
    }

    internal static (Recognition, string) DescribeRecognition(ModelProfile p) => DescribeRecognition(p, null, null);

    internal static (Recognition, string) DescribeRecognition(ModelProfile p, ModelProfile? variant, DeviceOverride? o)
    {
        if (variant is not null)
            return (Recognition.Recognized, $"Model recunoscut după valorile nominale raportate (catalog: {variant.Id})");
        if (!string.IsNullOrWhiteSpace(o?.DisplayName))
            return (Recognition.Recognized, "Configurat manual pentru acest dispozitiv (settings.json)");
        if (p.Id.StartsWith(ProfileStore.LearnedPrefix, StringComparison.OrdinalIgnoreCase))
            return (Recognition.Partial, "Recunoscut parțial: protocol identificat automat, model neconfirmat");
        if (p.IsInterfaceProfile || p.Usb.Count == 0 || p.Id.StartsWith("generic-", StringComparison.OrdinalIgnoreCase))
            return (Recognition.Partial, "Interfață recunoscută; modelul nu e în catalog – numele e construit din valorile raportate de UPS");
        return (Recognition.Recognized, "Model recunoscut (catalog)");
    }

    /// <summary>
    /// The board identified itself (firmware from "I" and/or nominal values from "F"): compute the fingerprint,
    /// apply the matching per-UPS settings, pick the catalog variant, and build the name.
    /// </summary>
    private void OnIdentity(UpsRating? rating, Protocol.MegatecParser.UpsInfo? info)
    {
        if (info is not null) _info = info;
        rating ??= _state.Rating;
        var identity = new BoardIdentity(_device.VidPid, _info?.Firmware, rating, _device.SerialNumber);
        _override = _settings.FindDevice(_state.Id, _idHasSerial, identity);
        var matchNote = _override is null
            ? "nicio setare pentru această amprentă"
            : _override.Match is null ? "setare găsită după numărul de serie" : "setare găsită după amprenta plăcii";

        // A board whose nominal current does not match the power cannot select a model variant by rating.
        var variant = rating is null || _interfaceProfile.RatingIsGeneric ? null : _findVariant?.Invoke(rating);
        _profile = ApplyOverride(variant is null ? _interfaceProfile : MergeVariant(_interfaceProfile, variant), _override);
        var (recognition, note) = DescribeRecognition(_interfaceProfile, variant, _override);
        Publish(_state with
        {
            Rating = rating,
            Firmware = _info?.Firmware,
            Fingerprint = identity.Fingerprint,
            SettingsMatch = matchNote,
            Manufacturer = _info?.Company ?? _state.Manufacturer,
            Product = _info?.Model ?? _state.Product,
            DisplayName = BuildDisplayName(_profile, _device, rating, _override),
            ProfileId = _profile.Id,
            Recognition = recognition,
            RecognitionNote = note,
            LoadMeasured = _profile.LoadMeasured,
            TemperatureMeasured = _profile.TemperatureMeasured,
            RatingIsGeneric = _interfaceProfile.RatingIsGeneric,
        });
    }

    private static string V(double? v, string fmt) =>
        v is { } x ? x.ToString(fmt, CultureInfo.InvariantCulture) + " V" : "indisponibilă";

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
                _driver = driver;
                Publish(_state with { Connection = ConnectionState.Connected, LastError = null, Commands = driver.SupportedCommands });
                Raise(everConnected ? UpsEventKind.Info : UpsEventKind.Connected,
                    everConnected ? "Legătura cu UPS-ul a fost refăcută."
                        : $"UPS conectat ({_device.VidPid}{(string.IsNullOrEmpty(_device.SerialNumber) ? "" : ", serie " + _device.SerialNumber)}, driver {_factory.DriverId}).");
                everConnected = true;

                await PollAsync(driver, ct).ConfigureAwait(false);
                if (driver.Fault is { } fault)
                {
                    Publish(_state with { LastError = fault.Message });
                    if (fault.Message != lastError) Raise(UpsEventKind.Info, $"Comunicare întreruptă: {fault.Message}");
                    lastError = fault.Message;
                }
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
                Publish(_state with { LastError = ex.Message });
                if (ex.Message != lastError) Raise(UpsEventKind.Info, $"Eroare de comunicare: {ex.Message}");
                lastError = ex.Message;
            }
            finally
            {
                _driver = null;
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

        if (_removed)
        {
            if (everConnected)
            {
                Publish(_state with { Connection = ConnectionState.Disconnected });
                Raise(UpsEventKind.Disconnected, "UPS deconectat de la USB.");
            }
            Ended = true;
        }
    }

    private volatile IUpsDriver? _driver;

    /// <summary>
    /// Sends a state-changing command to this UPS. The caller (UI) must have asked the user for confirmation.
    /// The driver's transport serialises it with the polling requests.
    /// </summary>
    public async Task<UpsCommandResult> ExecuteAsync(UpsCommand command, CancellationToken ct)
    {
        var driver = _driver;
        if (driver is null || _state.Connection is not (ConnectionState.Connected or ConnectionState.NoResponse))
            return new UpsCommandResult(false, "UPS-ul nu este conectat.");
        if (!driver.SupportedCommands.Contains(command))
            return new UpsCommandResult(false, "Comanda nu este disponibilă pentru acest UPS.");
        UpsCommandResult result;
        try { result = await driver.SendCommandAsync(command, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { result = new UpsCommandResult(false, ex.Message); }
        Raise(UpsEventKind.Info, $"Comandă „{Describe(command)}” la cererea utilizatorului: {result.Message}");
        return result;
    }

    public static string Describe(UpsCommand c) => c switch
    {
        UpsCommand.BeeperToggle => "avertizor sonor pornit/oprit",
        UpsCommand.BatteryTest10s => "test baterie 10 secunde",
        UpsCommand.CancelTask => "anulare test/operație",
        UpsCommand.BatteryMaintenance => "întreținere baterie",
        _ => c.ToString(),
    };

    private volatile bool _removed;
    private UpsReading? _lastSignature;
    private DateTimeOffset _lastChange = DateTimeOffset.Now;
    private bool _frozenReported;

    /// <summary>Called by the engine when Windows reports the interface was removed: stop at once.</summary>
    public void NotifyRemoved()
    {
        _removed = true;
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task PollAsync(IUpsDriver driver, CancellationToken ct)
    {
        UpsRating? rating = _state.Rating;
        for (var i = 0; i < 3 && rating is null && driver.Fault is null; i++)
            rating = await driver.ReadRatingAsync(ct).ConfigureAwait(false);
        string? infoText = null;
        for (var i = 0; i < 2 && infoText is null && driver.Fault is null; i++)
            infoText = await driver.ReadInfoAsync(ct).ConfigureAwait(false);
        OnIdentity(rating, Protocol.MegatecParser.ParseI(infoText));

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

                // Interfaces that cache the last UPS answer: identical replies for too long = stale data.
                var signature = reading with { Time = default };
                if (signature != _lastSignature)
                {
                    _lastSignature = signature;
                    _lastChange = now;
                    if (_frozenReported)
                    {
                        _frozenReported = false;
                        Raise(UpsEventKind.Info, "Datele UPS-ului s-au actualizat din nou.");
                    }
                }
                var frozen = _profile.FrozenAfterSeconds > 0 && now - _lastChange > TimeSpan.FromSeconds(_profile.FrozenAfterSeconds);
                if (!frozen)
                {
                    ApplyReading(reading, now);
                    if (driver.LastProblem is { } note && _state.LastError != note) Publish(_state with { LastError = note });
                }
                else if (!_frozenReported)
                {
                    _frozenReported = true;
                    var minutes = (int)(now - _lastChange).TotalMinutes;
                    var why = $"datele primite nu s-au mai schimbat de {Math.Max(1, minutes)} min – interfața USB a acestui model nu le reîmprospătează; starea afișată poate fi veche";
                    Publish(_state with { Connection = ConnectionState.NoResponse, StateSince = now, LastError = why });
                    Raise(UpsEventKind.NoResponse, $"Date înghețate: {why}.");
                }
            }
            else
            {
                var problem = driver.LastProblem ?? "fără răspuns la interogarea de stare";
                if (_state.LastError != problem) Publish(_state with { LastError = problem });
                // A first connection with no data at all goes to "no response" quickly instead of waiting the full stale time.
                var limit = _state.Reading is null ? TimeSpan.FromSeconds(Math.Min(10, _settings.StaleSeconds)) : TimeSpan.FromSeconds(_settings.StaleSeconds);
                if (!noResponseReported && now - lastAnswer > limit)
                {
                    noResponseReported = true;
                    Publish(_state with { Connection = ConnectionState.NoResponse, StateSince = now, LastError = problem });
                    Raise(UpsEventKind.NoResponse, $"UPS-ul nu trimite date: {problem}.");
                }
            }

            iteration++;
            if (_state.Rating is null && iteration % 30 == 0 && driver.Fault is null)
            {
                var r = await driver.ReadRatingAsync(ct).ConfigureAwait(false);
                if (r is not null) OnIdentity(r, null);
            }
            // The board may not have had its data yet when we connected (MEC0003 answers zeros at first): retry the
            // firmware ("I") until known, so the fingerprint – and the per-UPS settings – can be matched.
            if (_info?.Firmware is null && reading is { IsAllZero: false } && (iteration == 1 || iteration % 15 == 0) && driver.Fault is null)
            {
                var info = Protocol.MegatecParser.ParseI(await driver.ReadInfoAsync(ct).ConfigureAwait(false));
                if (info?.Firmware is not null)
                {
                    OnIdentity(null, info);
                    Raise(UpsEventKind.Info, $"Placa s-a identificat: {_state.Fingerprint}" +
                        (_override is null ? "." : $" – setare per UPS aplicată ({_state.DisplayName})."));
                }
            }

            var wait = TimeSpan.FromMilliseconds(_profile.PollIntervalMs) - (DateTimeOffset.Now - started);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
        }
    }

    private void ApplyReading(UpsReading r, DateTimeOffset now)
    {
        var (nominal, nominalSource) = EffectiveBatteryNominal(_profile, _override, _state.Rating, r);
        r = BatteryEstimator.NormalizeBatteryVoltage(r, nominal, _profile.Battery);
        var power = r.IsAllZero ? PowerState.UpsOff
            : r.UpsFault ? PowerState.UpsFault
            : r.BatteryLow ? PowerState.BatteryLow
            : r.OnBattery ? PowerState.OnBattery
            : PowerState.Online;
        var prev = _state.Power;
        BatteryEstimate? battery = r.BatteryChargePercent is { } reported
            ? new BatteryEstimate((int)Math.Round(reported),
                r.OnBattery ? BatteryMode.Discharging : reported >= 99.5 ? BatteryMode.Float : BatteryMode.Charging,
                Measured: true)
            : r.BatteryVoltage is > 0 && power != PowerState.UpsOff
                ? BatteryEstimator.Estimate(r.BatteryVoltage.Value, r.OnBattery, nominal, _profile.Battery)
                : null;   // neither a reported charge nor a battery voltage: unavailable
        var onBatt = power is PowerState.OnBattery or PowerState.BatteryLow || (power == PowerState.UpsFault && r.OnBattery);
        var changed = power != prev || _state.Connection != ConnectionState.Connected;

        Publish(_state with
        {
            Connection = ConnectionState.Connected,
            Power = power,
            Reading = r,
            Battery = battery,
            LastReadingTime = now,
            LastError = null,
            StateSince = changed ? now : _state.StateSince,
            OnBatterySince = onBatt ? (_state.OnBatterySince ?? now) : null,
            BatteryNominalVoltage = nominal,
            BatteryNominalSource = nominalSource,
        });

        if (power == prev) return;
        switch (power)
        {
            case PowerState.OnBattery when prev is PowerState.Online or PowerState.Unknown or PowerState.UpsOff:
                Raise(UpsEventKind.PowerFailed, $"Curent picat – UPS pe baterie (baterie {V(r.BatteryVoltage, "0.0")}).");
                break;
            case PowerState.BatteryLow:
                Raise(UpsEventKind.BatteryLow, $"Baterie descărcată (baterie {V(r.BatteryVoltage, "0.0")}).");
                break;
            case PowerState.UpsFault:
                Raise(UpsEventKind.UpsFault, "UPS-ul raportează defect.");
                break;
            case PowerState.UpsOff:
                Raise(UpsEventKind.UpsFault, "UPS-ul nu trimite date: interfața USB răspunde, dar primește doar zerouri (UPS oprit sau legătura cu placa UPS-ului întreruptă).");
                break;
            case PowerState.Online when prev is PowerState.OnBattery or PowerState.BatteryLow:
                Raise(UpsEventKind.PowerRestored, $"Curent revenit (rețea {V(r.InputVoltage, "0")}).");
                break;
            case PowerState.Online:
                Raise(UpsEventKind.Info, $"UPS în priză (rețea {V(r.InputVoltage, "0")}).");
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
