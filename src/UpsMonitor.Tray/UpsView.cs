using System.Globalization;
using UpsMonitor.Core.Model;
using PowerState = UpsMonitor.Core.Model.PowerState;

namespace UpsMonitor.Tray;

/// <summary>
/// Everything about one UPS: a header with the status, and four pages – overview (battery gauge, power flow,
/// values), live charts, commands and technical details. Values the UPS does not report are shown as unavailable.
/// </summary>
internal sealed class UpsView : UserControl
{
    private const string Unavailable = "indisponibil";
    private static readonly CultureInfo Ro = CultureInfo.GetCultureInfo("ro-RO");

    public string UpsId { get; }
    private readonly Func<string, UpsCommand, Task<UpsCommandResult>> _sendCommand;
    private UpsState? _state;

    // header
    private readonly HeaderBar _header = new() { Dock = DockStyle.Top, Height = 96 };
    private readonly TabStrip _tabs = new("Prezentare generală", "Date în timp real", "Comenzi", "Detalii tehnice") { Dock = DockStyle.Top };
    private readonly Panel[] _pages;

    // overview
    private readonly CardPanel _ringCard = new();
    private readonly BatteryRing _ring = new() { Dock = DockStyle.Fill };
    private readonly CardPanel _flowCard = new();
    private readonly PowerFlow _flow = new() { Dock = DockStyle.Fill };
    private readonly StatTile _tIn = new() { Caption = "Tensiune rețea", AccentColor = Theme.Accent };
    private readonly StatTile _tOut = new() { Caption = "Tensiune ieșire", AccentColor = Theme.Green };
    private readonly StatTile _tFreq = new() { Caption = "Frecvență", AccentColor = Color.FromArgb(0x0E, 0x9F, 0xB5) };
    private readonly StatTile _tLoad = new() { Caption = "Sarcină", AccentColor = Theme.Purple };
    private readonly StatTile _tTemp = new() { Caption = "Temperatură", AccentColor = Theme.Orange };
    private readonly StatTile _tBatt = new() { Caption = "Tensiune acumulator", AccentColor = Color.FromArgb(0x65, 0xA3, 0x0D) };
    private readonly CardPanel _alarmCard = new() { Height = 58 };
    private readonly Label _alarmText = Theme.MakeLabel("", Theme.BodyBold);

    // live data
    private readonly LineChart _chartVolt = new() { Dock = DockStyle.Fill, Unit = "V" };
    private readonly LineChart _chartBatt = new() { Dock = DockStyle.Fill, Unit = "%", FixedMin = 0, FixedMax = 100 };
    private readonly LineChart _chartBattV = new() { Dock = DockStyle.Fill, Unit = "V" };
    private readonly List<(DateTimeOffset, double)> _hIn = [], _hOut = [], _hPct = [], _hBattV = [];
    private DateTimeOffset? _lastSample;

    // commands
    private readonly FlowLayoutPanel _cmdList = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.Background, Margin = new Padding(0) };
    private readonly Label _cmdStatus = Theme.MakeLabel("", Theme.Body, Theme.Muted);
    private IReadOnlyList<UpsCommand>? _shownCommands;
    private bool _busy;

    // details
    private readonly TableLayoutPanel _details = new() { ColumnCount = 2, AutoSize = true, BackColor = Color.Transparent, Location = new Point(18, 50) };
    private readonly Dictionary<string, Label> _detailValues = new();
    private static readonly string[] DetailRows =
    [
        "Regim de funcționare", "Alarme active", "Baterie nominală", "Celule acumulator", "Tensiune acumulator",
        "Valori nominale raportate", "Producător / model", "Model / produs USB", "Număr de serie", "Firmware placă",
        "Amprentă placă", "Setări per UPS", "Recunoaștere", "Dispozitiv", "În starea actuală de", "Ultima citire", "Ultima eroare",
    ];

    public UpsView(string upsId, Func<string, UpsCommand, Task<UpsCommandResult>> sendCommand)
    {
        UpsId = upsId;
        _sendCommand = sendCommand;
        BackColor = Theme.Background;
        DoubleBuffered = true;

        _pages = Enumerable.Range(0, 4).Select(_ => new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Background, Visible = false }).ToArray();
        _pages[0].Visible = true;
        _tabs.SelectedChanged += i => { for (var p = 0; p < _pages.Length; p++) _pages[p].Visible = p == i; };

        BuildOverview(_pages[0]);
        BuildLive(_pages[1]);
        BuildCommands(_pages[2]);
        BuildDetails(_pages[3]);

        foreach (var p in _pages.Reverse()) Controls.Add(p);
        Controls.Add(_tabs);
        Controls.Add(_header);
    }

    // ---------------------------------------------------------------- layout of the pages

    private void BuildOverview(Panel page)
    {
        _ringCard.Controls.Add(_ring);
        _ringCard.Controls.Add(Theme.MakeLabel("ACUMULATOR", Theme.Caption, Theme.Muted));
        _flowCard.Controls.Add(_flow);
        _alarmText.Location = new Point(18, 19);
        _alarmCard.Controls.Add(_alarmText);
        page.Controls.AddRange([_ringCard, _flowCard, _alarmCard, _tIn, _tOut, _tFreq, _tLoad, _tTemp, _tBatt]);
        page.Layout += (_, _) => LayoutOverview(page);
    }

    private void LayoutOverview(Panel page)
    {
        const int m = 20, gap = 14;
        var w = Math.Max(640, page.ClientSize.Width - 2 * m);
        var y = m - page.VerticalScroll.Value;
        const int top = 380;
        _ringCard.SetBounds(m, y, 260, top);
        _ringCard.Controls[1].Location = new Point(18, 14);
        _ring.Margin = new Padding(0);
        _ringCard.Padding = new Padding(10, 40, 10, 10);
        _flowCard.SetBounds(m + 260 + gap, y, w - 260 - gap, top);
        _flowCard.Padding = new Padding(8, 10, 8, 8);
        y += top + gap;
        _alarmCard.SetBounds(m, y, w, 58);
        y += 58 + gap;
        var tiles = new[] { _tIn, _tOut, _tFreq, _tLoad, _tTemp, _tBatt };
        var cols = w >= 900 ? 3 : 2;
        var tw = (w - (cols - 1) * gap) / cols;
        for (var i = 0; i < tiles.Length; i++)
            tiles[i].SetBounds(m + i % cols * (tw + gap), y + i / cols * (104 + gap), tw, 104);
        var rows = (tiles.Length + cols - 1) / cols;
        page.AutoScrollMinSize = new Size(0, top + 58 + rows * (104 + gap) + 3 * gap + 2 * m);
    }

    private void BuildLive(Panel page)
    {
        var cards = new[]
        {
            (Title: "Tensiune rețea și ieșire (V)", Chart: _chartVolt),
            (Title: "Încărcare acumulator (%)", Chart: _chartBatt),
            (Title: "Tensiune acumulator (V)", Chart: _chartBattV),
        };
        var built = cards.Select(c =>
        {
            var card = new CardPanel { Padding = new Padding(12, 38, 16, 10) };
            var title = Theme.MakeLabel(c.Title, Theme.Section);
            title.Location = new Point(18, 12);
            card.Controls.Add(c.Chart);
            card.Controls.Add(title);
            page.Controls.Add(card);
            return card;
        }).ToArray();
        _chartVolt.Data.Add(new("Rețea", Theme.Accent, _hIn));
        _chartVolt.Data.Add(new("Ieșire", Theme.Green, _hOut));
        _chartBatt.Data.Add(new("Încărcare", Color.FromArgb(0x65, 0xA3, 0x0D), _hPct));
        _chartBattV.Data.Add(new("Acumulator", Theme.Orange, _hBattV));
        page.Layout += (_, _) =>
        {
            const int m = 20, gap = 14, h = 230;
            var w = Math.Max(600, page.ClientSize.Width - 2 * m);
            for (var i = 0; i < built.Length; i++) built[i].SetBounds(m, m - page.VerticalScroll.Value + i * (h + gap), w, h);
            page.AutoScrollMinSize = new Size(0, built.Length * (h + gap) + 2 * m);
        };
    }

    private void BuildCommands(Panel page)
    {
        var intro = new CardPanel();
        var title = Theme.MakeLabel("Comenzi către UPS", Theme.Section);
        title.Location = new Point(18, 14);
        var text = Theme.MakeLabel("Sunt afișate numai comenzile verificate pe acest tip de UPS. Fiecare comandă cere confirmare " +
                                   "(butonul implicit este „Nu”) și este trecută în jurnalul de evenimente.", Theme.Body, Theme.Muted, autoSize: false);
        text.Location = new Point(18, 42);
        _cmdStatus.Location = new Point(18, 86);
        intro.Controls.AddRange([title, text, _cmdStatus]);
        page.Controls.Add(intro);
        page.Controls.Add(_cmdList);
        page.Layout += (_, _) =>
        {
            const int m = 20;
            var w = Math.Max(600, page.ClientSize.Width - 2 * m);
            intro.SetBounds(m, m - page.VerticalScroll.Value, w, 118);
            text.Size = new Size(w - 36, 40);
            _cmdStatus.MaximumSize = new Size(w - 36, 0);
            _cmdList.Location = new Point(m, intro.Bottom + 14);
            foreach (Control c in _cmdList.Controls) c.Width = w;
        };
    }

    private void BuildDetails(Panel page)
    {
        var card = new CardPanel();
        var title = Theme.MakeLabel("Detalii tehnice", Theme.Section);
        title.Location = new Point(18, 14);
        _details.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
        _details.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foreach (var row in DetailRows)
        {
            _details.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _details.Controls.Add(new Label { Text = row, AutoSize = true, Font = Theme.Body, ForeColor = Theme.Muted, BackColor = Color.Transparent, Margin = new Padding(0, 5, 0, 5) });
            var v = new Label { Text = "–", AutoSize = true, Font = Theme.BodyBold, ForeColor = Theme.Text, BackColor = Color.Transparent, Margin = new Padding(0, 5, 0, 5) };
            _detailValues[row] = v;
            _details.Controls.Add(v);
        }
        card.Controls.Add(title);
        card.Controls.Add(_details);
        page.Controls.Add(card);
        page.Layout += (_, _) =>
        {
            const int m = 20;
            var w = Math.Max(600, page.ClientSize.Width - 2 * m);
            foreach (var v in _detailValues.Values) v.MaximumSize = new Size(w - 260, 0);
            card.SetBounds(m, m - page.VerticalScroll.Value, w, _details.PreferredSize.Height + 70);
            page.AutoScrollMinSize = new Size(0, card.Height + 2 * m);
        };
    }

    // ---------------------------------------------------------------- data

    public void UpdateState(UpsState s)
    {
        _state = s;
        var r = s.Reading;
        var hasData = r is not null && s.Power != PowerState.UpsOff;
        var (color, title, detail) = Ui.Describe(s);
        var mode = hasData ? r!.WorkMode : (UpsWorkMode?)null;
        if (mode == UpsWorkMode.Bypass && s.Connection == ConnectionState.Connected)
            (color, title, detail) = (Color.FromArgb(0xC2, 0x8A, 0x00), "OCOLIRE (BYPASS)", "Consumatorii primesc direct rețeaua – invertorul UPS-ului este ocolit");

        _header.Set(s.DisplayName, title, detail, color,
            s.LastReadingTime is { } t ? $"Ultima citire {t.ToLocalTime():HH:mm:ss}" : "Fără citiri încă",
            $"În această stare de {Ui.Duration(DateTimeOffset.Now - s.StateSince)}");

        string V(double? v, string fmt) => hasData && v is { } x ? x.ToString(fmt, Ro) : "–";

        // battery ring
        if (hasData && s.Battery is { Mode: not BatteryMode.Unknown } b)
        {
            var ringColor = b.Percent >= 50 ? Theme.Green : b.Percent >= 20 ? Theme.Orange : Theme.Red;
            _ring.Set(b.Percent, b.Measured ? $"raportat de UPS\n{ModeText(b.Mode)}" : $"estimat din tensiune\n{ModeText(b.Mode)}", ringColor);
        }
        else _ring.Set(null, "indisponibil", Theme.Gray);

        // flow diagram
        string Pair(double? v, double? f) => hasData && v is { } x ? $"{x.ToString("0.0", Ro)} V" + (f is { } hz ? $" · {hz.ToString("0.0", Ro)} Hz" : "") : "–";
        var inputText = hasData && r!.InputVoltageReliable == false ? "indisponibilă" : Pair(r?.InputVoltage, mode == UpsWorkMode.Battery ? null : r?.Frequency);
        _flow.Set(mode, inputText, hasData ? "aceeași sursă ca rețeaua" : "–",
            Pair(r?.OutputVoltage, r?.Frequency) + (hasData && s.LoadMeasured && r!.LoadPercent is { } lp ? $"\nsarcină {lp} %" : ""),
            hasData && r!.BatteryVoltage is { } bv ? $"{bv.ToString("0.0", Ro)} V" + (s.Battery is { } bb ? $" · {bb.Percent} %" : "") : "–",
            hasData ? s.Battery?.Percent : null);

        // alarms strip
        var alarms = hasData ? r!.Alarms() : [];
        _alarmCard.SurfaceColor = alarms.Count == 0 ? Theme.Surface : Theme.Tint(Theme.Red);
        _alarmText.ForeColor = alarms.Count == 0 ? (hasData ? Theme.Green : Theme.Muted) : Theme.Red;
        _alarmText.Text = !hasData ? "Alarme: indisponibile (nu există date de la UPS)"
            : alarms.Count == 0 ? "✓  Nicio alarmă activă" : "⚠  " + string.Join("   •   ", alarms);
        _alarmCard.Invalidate();

        // tiles
        _tIn.Set(hasData && r!.InputVoltageReliable == false ? Unavailable : V(r?.InputVoltage, "0.0"), "V",
            hasData && r!.InputVoltageReliable == false ? "câmp corupt de interfața USB" : "intrare UPS", dim: !hasData);
        _tOut.Set(V(r?.OutputVoltage, "0.0"), "V", "spre consumatori", dim: !hasData);
        _tFreq.Set(V(r?.Frequency, "0.0"), "Hz", "rețea / ieșire", dim: !hasData);
        _tLoad.Set(!s.LoadMeasured && hasData ? Unavailable : hasData && r!.LoadPercent is { } load ? load.ToString(Ro) : "–", !s.LoadMeasured ? "" : "%",
            !s.LoadMeasured ? "valoare fixă la acest model" : "din puterea nominală", dim: !hasData || !s.LoadMeasured);
        _tTemp.Set(!s.TemperatureMeasured && hasData ? Unavailable : V(r?.Temperature, "0"), !s.TemperatureMeasured ? "" : "°C",
            !s.TemperatureMeasured ? "valoare fixă la acest model" : "interior UPS", dim: !hasData || !s.TemperatureMeasured);
        _tBatt.Set(V(r?.BatteryVoltage, "0.0"), "V",
            hasData && r!.BatteryCellVoltage is { } cell && r.BatteryCells is { } cells ? $"{cell.ToString("0.00", Ro)} V pe celulă × {cells} celule" : "tot acumulatorul",
            dim: !hasData);

        // history for the charts (one point per new reading)
        if (hasData && s.LastReadingTime is { } rt && rt != _lastSample)
        {
            _lastSample = rt;
            Add(_hIn, rt, r!.InputVoltageReliable ? r.InputVoltage : null);
            Add(_hOut, rt, r.OutputVoltage);
            Add(_hPct, rt, s.Battery?.Percent);
            Add(_hBattV, rt, r.BatteryVoltage);
            if (_pages[1].Visible) { _chartVolt.Invalidate(); _chartBatt.Invalidate(); _chartBattV.Invalidate(); }
        }

        UpdateCommands(s.Connection == ConnectionState.Connected ? s.Commands : []);
        UpdateBeeper(hasData && r!.StatusBits.Length == 8 ? r.BeeperOn : null);
        UpdateDetails(s, hasData, mode);
    }

    private static void Add(List<(DateTimeOffset, double)> list, DateTimeOffset t, double? v)
    {
        if (v is null) return;
        list.Add((t, v.Value));
        var cut = DateTimeOffset.Now - TimeSpan.FromMinutes(16);
        while (list.Count > 0 && list[0].Item1 < cut) list.RemoveAt(0);
    }

    private static string ModeText(BatteryMode m) => m switch
    {
        BatteryMode.Float => "plin – întreținere",
        BatteryMode.Charging => "se încarcă",
        BatteryMode.Discharging => "se descarcă",
        _ => "",
    };

    private static string WorkModeText(UpsWorkMode? m) => m switch
    {
        UpsWorkMode.Mains => "Rețea (normal)",
        UpsWorkMode.Avr => "Rețea – stabilizator AVR activ",
        UpsWorkMode.Battery => "Baterie",
        UpsWorkMode.Test => "Test baterie",
        UpsWorkMode.Bypass => "Ocolire (bypass)",
        UpsWorkMode.Fault => "Defect",
        UpsWorkMode.Off => "UPS-ul nu trimite date",
        _ => Unavailable,
    };

    private void UpdateDetails(UpsState s, bool hasData, UpsWorkMode? mode)
    {
        var r = s.Reading;
        var c = Ro;
        void Set(string k, string v) { if (_detailValues[k].Text != v) _detailValues[k].Text = v; }
        Set("Regim de funcționare", WorkModeText(mode) + (hasData && r!.StatusBits.Length > 0 ? $"   (biți de stare {r.StatusBits})" : ""));
        var alarms = hasData ? r!.Alarms() : [];
        Set("Alarme active", !hasData ? Unavailable : alarms.Count == 0 ? "niciuna" : string.Join(", ", alarms));
        Set("Baterie nominală", s.BatteryNominalVoltage is { } bn ? $"{bn.ToString("0.##", c)} V ({s.BatteryNominalSource})" : Unavailable);
        Set("Celule acumulator", s.BatteryNominalVoltage is { } nv && nv >= 2
            ? $"{(int)Math.Round(nv / 2)} celule = {(int)Math.Round(nv / 12)} × baterie de 12 V (calculat din tensiunea nominală; UPS-ul nu trimite numărul de celule)"
            : Unavailable);
        Set("Tensiune acumulator", hasData && r!.BatteryVoltage is { } bv
            ? $"{bv.ToString("0.00", c)} V" + (r.BatteryCellVoltage is { } cell && r.BatteryCells is { } cells ? $" (UPS-ul raportează {cell.ToString("0.00", c)} V pe celulă × {cells})" : "")
            : Unavailable);
        Set("Valori nominale raportate", s.Rating is { } f
            ? $"{f.Voltage:0} V · {f.Current:0.#} A · baterie {f.BatteryVoltage:0.##} V · {f.Frequency:0} Hz" + (s.RatingIsGeneric ? " (curentul nu identifică modelul)" : "")
            : Unavailable);
        Set("Producător / model", string.Join(" · ", new[] { s.Manufacturer, s.Product }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } pm ? pm : Unavailable);
        Set("Model / produs USB", s.Product ?? Unavailable);
        Set("Număr de serie", string.IsNullOrWhiteSpace(s.SerialNumber) ? Unavailable : s.SerialNumber!);
        Set("Firmware placă", s.Firmware ?? Unavailable);
        Set("Amprentă placă", s.Fingerprint ?? "se citește…");
        Set("Setări per UPS", s.SettingsMatch ?? "–");
        Set("Recunoaștere", s.RecognitionNote);
        Set("Dispozitiv", $"USB {s.VidPid} · driver {s.DriverId} · profil {s.ProfileId}");
        Set("În starea actuală de", Ui.Duration(DateTimeOffset.Now - s.StateSince));
        Set("Ultima citire", s.LastReadingTime is { } t ? t.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", c) : "–");
        Set("Ultima eroare", s.LastError ?? "–");
    }

    // ---------------------------------------------------------------- commands

    private static (string Title, string Text, string Button, bool Risky) CommandInfo(UpsCommand c) => c switch
    {
        UpsCommand.BeeperToggle => ("Avertizor sonor",
            "Bipurile pe care le face UPS-ul (de exemplu când trece pe baterie). Comanda le comută: dacă sunt pornite le oprește, dacă sunt oprite le pornește.",
            "Comută avertizorul", false),
        UpsCommand.BatteryTest10s => ("Test baterie 10 secunde",
            "UPS-ul trece pe baterie aproximativ 10 secunde, apoi revine automat pe rețea. Dacă bateria e slabă, aparatele legate se pot opri.",
            "Pornește testul", true),
        UpsCommand.BatteryMaintenance => ("Întreținere baterie",
            "UPS-ul trece pe baterie și o descarcă până când apeși „Anulează” sau până când bateria scade. Durează mult.",
            "Pornește întreținerea", true),
        UpsCommand.CancelTask => ("Anulează testul / întreținerea", "Oprește testul de baterie sau întreținerea în curs.", "Anulează", false),
        _ => (c.ToString(), "", "Trimite", false),
    };

    // beeper card: shows the state reported by the UPS (status bit 0) and a button named after what it will do
    private Label? _beeperTitle;
    private Button? _beeperButton;
    private bool? _beeperOn;

    private void UpdateBeeper(bool? on)
    {
        if (_beeperTitle is null || _beeperButton is null) return;
        _beeperOn = on;
        var title = on switch { true => "Avertizor sonor: PORNIT", false => "Avertizor sonor: OPRIT", _ => "Avertizor sonor: stare indisponibilă" };
        var button = on switch { true => "Oprește avertizorul", false => "Pornește avertizorul", _ => "Comută avertizorul" };
        if (_beeperTitle.Text != title) _beeperTitle.Text = title;
        _beeperTitle.ForeColor = on == true ? Theme.Green : Theme.Text;
        if (_beeperButton.Text != button)
        {
            _beeperButton.Text = button;
            _beeperButton.Parent?.PerformLayout();
            if (_beeperButton.Parent is { } card) _beeperButton.Location = new Point(card.Width - _beeperButton.Width - 18, (card.Height - _beeperButton.Height) / 2);
        }
    }

    private void UpdateCommands(IReadOnlyList<UpsCommand> commands)
    {
        if (_shownCommands is not null && commands.SequenceEqual(_shownCommands)) return;
        _shownCommands = commands;
        _cmdList.SuspendLayout();
        foreach (Control c in _cmdList.Controls) c.Dispose();
        _cmdList.Controls.Clear();
        _beeperTitle = null;
        _beeperButton = null;
        if (commands.Count == 0)
        {
            var empty = new CardPanel { Height = 70, Margin = new Padding(0, 0, 0, 12) };
            var l = Theme.MakeLabel("Pentru acest UPS nu există comenzi verificate (sau UPS-ul nu este conectat acum).", Theme.Body, Theme.Muted);
            l.Location = new Point(18, 24);
            empty.Controls.Add(l);
            _cmdList.Controls.Add(empty);
        }
        foreach (var command in commands)
        {
            var (title, text, buttonText, risky) = CommandInfo(command);
            var card = new CardPanel { Height = 92, Margin = new Padding(0, 0, 0, 12) };
            var t = Theme.MakeLabel(title, Theme.BodyBold);
            t.Location = new Point(18, 16);
            var d = Theme.MakeLabel(text, Theme.Small, Theme.Muted, autoSize: false);
            d.Location = new Point(18, 42);
            var b = Theme.MakeButton(buttonText, primary: true, color: risky ? Theme.Orange : Theme.Accent);
            if (command == UpsCommand.BeeperToggle) (_beeperTitle, _beeperButton) = (t, b);
            b.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            b.Click += async (_, _) => await RunCommandAsync(command);
            card.Controls.AddRange([t, d, b]);
            card.Resize += (_, _) =>
            {
                b.Location = new Point(card.Width - b.Width - 18, (card.Height - b.Height) / 2);
                d.Size = new Size(Math.Max(100, b.Left - 36), 40);
            };
            _cmdList.Controls.Add(card);
        }
        _cmdList.ResumeLayout();
        _pages[2].PerformLayout();
        UpdateBeeper(_beeperOn);
    }

    private async Task RunCommandAsync(UpsCommand command)
    {
        if (_busy) return;
        var (title, text, buttonText, risky) = CommandInfo(command);
        if (command == UpsCommand.BeeperToggle)
        {
            (title, text) = _beeperOn switch
            {
                true => ("Oprește avertizorul", "Avertizorul sonor al UPS-ului este acum PORNIT. După comandă, UPS-ul nu va mai bipăi."),
                false => ("Pornește avertizorul", "Avertizorul sonor al UPS-ului este acum OPRIT. După comandă, UPS-ul va bipăi din nou la evenimente (de exemplu când trece pe baterie)."),
                _ => ("Comută avertizorul", text),
            };
        }
        else title = buttonText;
        var answer = MessageBox.Show(FindForm(), $"{text}\n\n{title}?", "Confirmare comandă UPS",
            MessageBoxButtons.YesNo, risky ? MessageBoxIcon.Warning : MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;
        _busy = true;
        foreach (Control card in _cmdList.Controls) foreach (Control c in card.Controls) if (c is Button bt) bt.Enabled = false;
        _cmdStatus.ForeColor = Theme.Muted;
        _cmdStatus.Text = $"Se trimite „{title}”…";
        try
        {
            var result = await _sendCommand(UpsId, command);
            _cmdStatus.ForeColor = result.Sent ? Theme.Green : Theme.Red;
            _cmdStatus.Text = $"{DateTime.Now:HH:mm:ss} – „{title}”: {result.Message}";
        }
        catch (Exception ex)
        {
            _cmdStatus.ForeColor = Theme.Red;
            _cmdStatus.Text = $"„{title}” nu a fost trimisă: {ex.Message}";
        }
        finally
        {
            _busy = false;
            foreach (Control card in _cmdList.Controls) foreach (Control c in card.Controls) if (c is Button bt) bt.Enabled = true;
        }
    }

    /// <summary>Title of the UPS, colored status pill and the time information.</summary>
    private sealed class HeaderBar : Control
    {
        private string _name = "", _status = "", _detail = "", _right1 = "", _right2 = "";
        private Color _color = Theme.Gray;

        public HeaderBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Surface;
        }

        public void Set(string name, string status, string detail, Color color, string right1, string right2)
        {
            if ((name, status, detail, color, right1, right2) == (_name, _status, _detail, _color, _right1, _right2)) return;
            (_name, _status, _detail, _color, _right1, _right2) = (name, status, detail, color, right1, right2);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var rightW = 230;
            TextRenderer.DrawText(g, _name, Theme.Title, new Rectangle(24, 14, Width - rightW - 40, 32), Theme.Text,
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            var pw = Theme.DrawPill(g, _status, Theme.Caption, _color, 24, 54, solid: true);
            TextRenderer.DrawText(g, _detail, Theme.Body, new Rectangle(24 + pw + 12, 57, Width - rightW - pw - 60, 20), Theme.Muted,
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, _right1, Theme.BodyBold, new Rectangle(Width - rightW - 20, 22, rightW, 20), Theme.Text, TextFormatFlags.Right | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, _right2, Theme.Small, new Rectangle(Width - rightW - 20, 46, rightW, 20), Theme.Muted, TextFormatFlags.Right | TextFormatFlags.NoPadding);
        }
    }
}
