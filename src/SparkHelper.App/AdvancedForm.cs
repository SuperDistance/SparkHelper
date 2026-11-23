using SparkHelper.Core;
using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;
using SparkHelper.Core.Service;
using SparkHelper.Core.Tuning;

namespace SparkHelper.App;

/// <summary>Two-column tuning & settings window (no scrolling): CPU, GPU, display/fan, system, battery.</summary>
internal sealed class AdvancedForm : Form
{
    readonly MainForm _main;
    AppConfig Cfg => _main.Cfg;
    bool _loading;

    TrackBar _maxAc = null!, _maxDc = null!, _epp = null!;
    Label _maxAcLbl = null!, _maxDcLbl = null!, _eppLbl = null!, _helperLbl = null!, _coolLbl = null!, _fanProfile = null!, _batLbl = null!, _status = null!;
    ComboBox _boost = null!, _coolAc = null!, _coolDc = null!, _fanMode = null!;
    Label _fanModeLbl = null!;
    // Index order of the fan mode list.
    static readonly FirmwareThermal[] FanModes = { FirmwareThermal.Adaptive, FirmwareThermal.Performance, FirmwareThermal.Balanced, FirmwareThermal.Cool, FirmwareThermal.Quiet };
    NumericUpDown _freq = null!, _gpuMax = null!;
    PillToggle _refresh = null!, _startup = null!, _stall = null!, _osd = null!, _csv = null!, _keepDisplay = null!;

    public AdvancedForm(MainForm main)
    {
        _main = main;
        AutoScaleMode = AutoScaleMode.None;
        Text = "SparkHelper — Tuning & settings";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        BackColor = Theme.Bg; ForeColor = Theme.Fg;
        Font = new Font("Segoe UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(716, 594);
        Icon = main.Icon;
        BuildUi();
        float dpi = DeviceDpi / 96f;
        if (dpi > 1.01f) Scale(new SizeF(dpi, dpi));
        Reload();
    }

    // No focus rectangle on the first slider when the window opens.
    protected override void OnShown(EventArgs e) { base.OnShown(e); ActiveControl = null; }

    protected override bool ShowFocusCues => false;

    T Add<T>(T c, int x, int y, int w, int h) where T : Control { c.SetBounds(x, y, w, h); Controls.Add(c); return c; }
    Label Text9(string t, int x, int y, int w, int h = 18, bool dim = false) =>
        Add(new Label { Text = t, UseMnemonic = false, ForeColor = dim ? Theme.Dim : Theme.Fg, BackColor = Theme.Bg, AutoSize = false, Font = new Font("Segoe UI", dim ? 8f : 9f) }, x, y, w, h);

    /// <summary>Apply once the user lets go: mouse release, or the end of a keyboard change (arrows, PgUp/PgDn, Home/End).</summary>
    void OnRelease(TrackBar tb, Action apply)
    {
        int applied = int.MinValue;
        void Go() { if (_loading || tb.Value == applied) return; applied = tb.Value; apply(); }
        tb.MouseUp += (_, _) => Go();
        tb.KeyUp += (_, _) => Go();
        tb.ValueChanged += (_, _) => { if (_loading) applied = tb.Value; };   // values loaded from Windows count as applied
    }

    (TrackBar, Label) Slider(string title, int x, int y, int w, int min, int max)
    {
        Text9(title, x, y, w - 50);
        var val = Add(new Label { ForeColor = Theme.Accent, BackColor = Theme.Bg, TextAlign = ContentAlignment.TopRight, AutoSize = false }, x + w - 50, y, 50, 18);
        var tb = Add(new TrackBar { Minimum = min, Maximum = max, TickStyle = TickStyle.None, BackColor = Theme.Bg, AutoSize = false }, x - 4, y + 18, w + 8, 26);
        return (tb, val);
    }

    void BuildUi()
    {
        const int L = 16, R = 370, CW = 330;
        // ---------------- CPU (left)
        Add(new Caption("CPU"), L, 14, 200, 16);
        (_maxAc, _maxAcLbl) = Slider("Max processor state — plugged in", L, 34, CW, 30, 100);
        (_maxDc, _maxDcLbl) = Slider("Max processor state — battery", L, 84, CW, 30, 100);
        _maxAc.ValueChanged += (_, _) => _maxAcLbl.Text = $"{_maxAc.Value}%";
        _maxDc.ValueChanged += (_, _) => _maxDcLbl.Text = $"{_maxDc.Value}%";
        OnRelease(_maxAc, () => Apply(PowerControl.SetCpuMax(true, (uint)_maxAc.Value), $"CPU max (AC) {_maxAc.Value}%"));
        OnRelease(_maxDc, () => Apply(PowerControl.SetCpuMax(false, (uint)_maxDc.Value), $"CPU max (battery) {_maxDc.Value}%"));
        (_epp, _eppLbl) = Slider("Energy preference — plugged in (0 = performance)", L, 134, CW, 0, 100);
        _epp.ValueChanged += (_, _) => _eppLbl.Text = _epp.Value.ToString();
        OnRelease(_epp, () => Apply(PowerControl.SetEpp(true, (uint)_epp.Value, false) | PowerControl.SetEpp(true, (uint)_epp.Value, true), $"EPP (AC) {_epp.Value}"));

        Text9("Boost policy", L, 192, 120);
        _boost = Add(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Fg }, L + 130, 189, CW - 130, 24);
        _boost.Items.AddRange(Enum.GetNames<BoostMode>());
        _boost.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _boost.SelectedItem is not string s) return;
            var bm = Enum.Parse<BoostMode>(s);
            Apply(PowerControl.SetBoost(true, bm) | PowerControl.SetBoost(false, bm), $"Boost {bm}");
        };
        Text9("Frequency cap, plugged in (MHz)", L, 224, 230);
        _freq = Add(new NumericUpDown { Minimum = 0, Maximum = 6000, Increment = 100, BackColor = Theme.Card, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle }, L + 236, 221, 94, 24);
        var fApply = Add(new FlatButton { Text = "Apply frequency cap" }, L, 250, CW, 28);
        fApply.Click += (_, _) => Apply(PowerControl.SetCpuFreqMax(true, (uint)_freq.Value), $"CPU frequency cap (AC) {(_freq.Value == 0 ? "none" : $"{_freq.Value} MHz")}");
        Text9("0 = no cap. Profiles set these too; changes here last until the next profile switch.", L, 284, CW, 30, dim: true);

        // ---------------- Battery (left, bottom)
        Add(new Caption("Battery"), L, 324, 200, 16);
        _batLbl = Text9("", L, 342, CW, 54, dim: true);
        var drain = Add(new FlatButton { Text = "How to measure drain per profile" }, L, 400, CW, 28);
        drain.Click += (_, _) => MessageBox.Show(this, "Unplug the charger, leave the laptop idle, then run:\n\n  spark draintest\n\nIt applies each profile, waits for it to settle and measures system draw with the battery fuel gauge only.", "Drain test", MessageBoxButtons.OK, MessageBoxIcon.Information);

        // ---------------- Sustained performance (left, bottom)
        Add(new Caption("HP sustained performance"), L, 446, 250, 16);
        Text9("Why GPU power drops after a few minutes, NVPCF health, power history, and an opt-in guarded controller.", L, 464, CW, 30, dim: true);
        var sus = Add(new FlatButton { Text = "Sustained performance…" }, L, 498, CW, 28);
        sus.Click += (_, _) => _main.OpenSustained();

        // ---------------- GPU (right)
        Add(new Caption("GPU"), R, 14, 200, 16);
        var caps = GpuTuning.Capabilities();
        Text9($"Driver: power limit {(caps.PowerLimit ? "available" : "not exposed")} · clock offsets {(caps.OffsetsUnlocked ? "available" : "locked")} · voltage {(caps.VoltageControl ? "available" : "not exposed")}. Clock cap = practical undervolt.", R, 30, CW, 30, dim: true);
        Text9("Max clock for the current profile (MHz)", R, 60, 220);
        _gpuMax = Add(new NumericUpDown { Minimum = Math.Max(208, caps.MinMHz), Maximum = Math.Max(3003, caps.MaxMHz), Increment = 100, BackColor = Theme.Card, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle }, R + 236, 57, 94, 24);
        var cap = Add(new FlatButton { Text = "Cap", Primary = true }, R, 84, 160, 28);
        cap.Click += async (_, _) => await SetGpuCapAsync((uint)_gpuMax.Value);
        var uncap = Add(new FlatButton { Text = "Uncap" }, R + 170, 84, 160, 28);
        uncap.Click += async (_, _) => await SetGpuCapAsync(0);
        _helperLbl = Text9("", R, 118, 160, 28);
        var inst = Add(new FlatButton { Text = "Install helper" }, R + 170, 116, 80, 28);
        inst.Click += async (_, _) => await HelperAsync("install");
        var rem = Add(new FlatButton { Text = "Remove" }, R + 256, 116, 74, 28);
        rem.Click += async (_, _) => await HelperAsync("uninstall");
        Text9("The helper applies GPU caps and auto-switch at logon, resume and AC/battery change without UAC prompts.", R, 148, CW, 30, dim: true);

        // ---------------- Display & fan (right)
        Add(new Caption("Display & fan"), R, 186, 200, 16);
        _refresh = Add(new PillToggle { Text = "Auto refresh rate (60 Hz in Battery Saver)" }, R, 204, CW, 28);
        _refresh.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            bool on = _refresh.Checked; _main.Cfg = AppConfig.Update(c => c.AutoRefreshRate = on);
            Status(_refresh.Checked ? "Auto refresh on — note: display mode changes can trigger RTX Spark driver stalls" : "Auto refresh off");
        };
        _coolLbl = Text9("", R, 236, CW, 32, dim: true);
        _fanProfile = Text9("", R, 272, CW);
        int pw = (CW - 8) / 2;
        _coolAc = CoolingChoice("Plugged in", R, pw, ac: true);
        _coolDc = CoolingChoice("On battery", R + pw + 8, pw, ac: false);
        _fanModeLbl = Text9("Fan mode", R, 341, 150);
        _fanMode = Add(new ComboBox { AccessibleName = "Firmware fan mode", DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Fg }, R + 150, 338, CW - 150, 24);
        _fanMode.Items.AddRange(FanModes.Select(m => (object)HpThermalProfile.Label(m)).ToArray());
        _fanMode.SelectionChangeCommitted += async (_, _) =>
        {
            if (_fanMode.SelectedIndex < 0) return;
            var want = FanModes[_fanMode.SelectedIndex];
            if (HpThermalProfile.LimitsPower(want) &&
                MessageBox.Show(this, HpThermalProfile.PowerLimitWarning + $"\n\nUse {want} for the {Cfg.CurrentMode} profile anyway?",
                    "Fan mode limits power", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                ReloadCooling();
                return;
            }
            Status($"Fan mode {want}…");
            try { Status(await Task.Run(() => ModeManager.SaveFanMode(AppConfig.Load(), want))); }
            catch (Exception ex) { Status(ex.Message); }
            _main.Cfg = AppConfig.Load();
            ReloadCooling();
        };

        // ---------------- System (right)
        Add(new Caption("System"), R, 386, 200, 16);
        _startup = Add(new PillToggle { Text = "Start with Windows" }, R, 404, pw, 28);
        _startup.CheckedChanged += (_, _) => { if (_loading) return; try { Startup.Set(_startup.Checked); Status($"Start with Windows {(_startup.Checked ? "on" : "off")}"); } catch (Exception ex) { Status(ex.Message); } };
        _stall = Add(new PillToggle { Text = "Driver stall alerts" }, R + pw + 8, 404, pw, 28);
        _stall.CheckedChanged += (_, _) => { if (_loading) return; bool on = _stall.Checked; _main.Cfg = AppConfig.Update(c => c.StallAlerts = on); };
        _osd = Add(new PillToggle { Text = "On-screen notices" }, R, 438, pw, 28);
        _osd.CheckedChanged += (_, _) => { if (_loading) return; bool on = _osd.Checked; _main.Cfg = AppConfig.Update(c => c.ShowOsd = on); };
        _csv = Add(new PillToggle { Text = "Log sensors to CSV" }, R + pw + 8, 438, pw, 28);
        _csv.CheckedChanged += (_, _) => { if (!_loading) _main.ToggleCsv(_csv.Checked); };
        var cfgBtn = Add(new FlatButton { Text = "Open config folder" }, R, 472, pw, 28);
        cfgBtn.Click += (_, _) => { try { System.Diagnostics.Process.Start("explorer.exe", AppConfig.Folder); } catch { } };
        var nvBtn = Add(new FlatButton { Text = "Open NVIDIA app" }, R + pw + 8, 472, pw, 28);
        nvBtn.Click += (_, _) => Core.Memory.UnifiedMemory.OpenNvidiaApp();
        _keepDisplay = Add(new PillToggle { Text = "Keep screen on while the GPU is busy (avoids a driver crash on wake)" }, R, 506, CW, 28);
        _keepDisplay.CheckedChanged += (_, _) => { if (_loading) return; bool on = _keepDisplay.Checked; _main.Cfg = AppConfig.Update(c => c.KeepDisplayOnGpuBusy = on); };
        Text9(string.IsNullOrEmpty(Cfg.CycleHotkey) ? "" : $"{Cfg.CycleHotkey} cycles profiles · edit CycleHotkey in config.json", R, 540, CW, 18, dim: true);

        _status = Add(new Label { ForeColor = Theme.Faint, BackColor = Theme.Bg, Font = new Font("Segoe UI", 7.75f), AutoSize = false, AutoEllipsis = true }, L, 570, 716 - 2 * L, 18);
    }

    ComboBox CoolingChoice(string label, int x, int width, bool ac)
    {
        Text9(label, x, 290, width, dim: true);
        var choice = Add(new ComboBox { AccessibleName = $"Cooling policy, {label}", DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Fg }, x, 306, width, 24);
        choice.Items.AddRange(new object[] { "Captured default", "Active", "Passive" });
        choice.SelectionChangeCommitted += (_, _) =>
        {
            var policy = choice.SelectedIndex switch { 1 => CoolingPolicy.Active, 2 => CoolingPolicy.Passive, _ => (CoolingPolicy?)null };
            try { Status(ModeManager.SaveCoolingPolicy(ac, policy, Cfg.CurrentMode)); }
            catch (Exception ex) { Status(ex.Message); }
            _main.Cfg = AppConfig.Load();
            ReloadCooling();
        };
        return choice;
    }

    void ReloadCooling()
    {
        var mode = Cfg.Find(Cfg.CurrentMode);
        var ac = PowerControl.GetCooling(true);
        var dc = PowerControl.GetCooling(false);
        bool fanMode = HpThermalProfile.IsPresent;
        _coolLbl.Text = $"Display {DisplayRefresh.CurrentHz} Hz (max {DisplayRefresh.AvailableHz().DefaultIfEmpty(60).Max()})\n" +
            (fanMode ? "Fan mode picks the firmware fan table (via tuning helper)" : "Fan curve managed by firmware");
        _fanModeLbl.Text = fanMode ? $"Fan mode · {mode?.Name ?? "no profile"}" : "Fan mode: not exposed";
        _fanMode.Enabled = fanMode && mode is not null;
        _fanMode.SelectedIndex = fanMode ? Array.IndexOf(FanModes, mode?.FanMode ?? FirmwareThermal.Adaptive) : -1;
        _fanProfile.Text = mode is null ? "Select a profile to edit Windows cooling policy" : $"Windows cooling policy · {mode.Name}";
        SetChoice(_coolAc, mode?.CoolingAc, ac);
        SetChoice(_coolDc, mode?.CoolingDc, dc);

        void SetChoice(ComboBox choice, CoolingPolicy? configured, CoolingPolicy? current)
        {
            choice.Enabled = mode is not null && current.HasValue;
            choice.SelectedIndex = (mode is null ? current : configured) switch
            {
                CoolingPolicy.Active => 1,
                CoolingPolicy.Passive => 2,
                _ => current.HasValue ? 0 : -1,
            };
        }
    }

    internal void Reload()
    {
        _loading = true;
        try
        {
            _maxAc.Value = (int)Math.Clamp(PowerControl.GetCpuMax(true) ?? 100, 30, 100); _maxAcLbl.Text = $"{_maxAc.Value}%";
            _maxDc.Value = (int)Math.Clamp(PowerControl.GetCpuMax(false) ?? 100, 30, 100); _maxDcLbl.Text = $"{_maxDc.Value}%";
            _epp.Value = (int)Math.Clamp(PowerControl.GetEpp(true, true) ?? 30, 0, 100); _eppLbl.Text = _epp.Value.ToString();
            _boost.SelectedItem = (PowerControl.GetBoost(true) ?? BoostMode.Aggressive).ToString();
            _freq.Value = Math.Min(_freq.Maximum, PowerControl.GetCpuFreqMax(true) ?? 0);
            var cur = Cfg.Find(Cfg.CurrentMode);
            _gpuMax.Value = cur?.GpuMaxClockMHz is uint gc && gc > 0 ? Math.Clamp(gc, _gpuMax.Minimum, _gpuMax.Maximum) : _gpuMax.Maximum;
            _helperLbl.Text = TuningHelper.IsInstalled ? "Tuning helper: installed" : "Tuning helper: not installed";
            _helperLbl.ForeColor = TuningHelper.IsInstalled ? Theme.Fg : Theme.Warn;
            _refresh.SetQuiet(Cfg.AutoRefreshRate);
            ReloadCooling();
            _startup.SetQuiet(Startup.IsEnabled);
            _stall.SetQuiet(Cfg.StallAlerts);
            _osd.SetQuiet(Cfg.ShowOsd);
            _keepDisplay.SetQuiet(Cfg.KeepDisplayOnGpuBusy);
            _csv.SetQuiet(_main.Csv is not null);
            var bh = BatteryInfo.Read();
            _batLbl.Text = bh is null ? "No battery information." :
                $"Health {bh.HealthPct:0}% · {bh.FullChargeWh:0.0} of {bh.DesignWh:0.0} Wh design · {bh.Cycles} cycles · {bh.Chemistry}\n" +
                $"Recent AC/battery changes (1 h): {Core.Diagnostics.EventReport.PowerSourceChanges(TimeSpan.FromHours(1))} — many in a short time suggest a loose USB-C cable or charger.";
        }
        finally { _loading = false; }
    }

    void Apply(uint status, string what) => Status(status == 0 ? what : $"{what}: failed (0x{status:X})");

    async Task SetGpuCapAsync(uint cap)
    {
        if (Cfg.Find(Cfg.CurrentMode) is not null)
            _main.Cfg = AppConfig.Update(c => { if (c.Find(c.CurrentMode) is { } m) m.GpuMaxClockMHz = cap; });
        string what = cap == 0 ? "GPU uncapped" : $"GPU cap {cap} MHz";
        if (await Task.Run(TuningHelper.TriggerApply)) { Status($"{what} saved to {Cfg.CurrentMode}, applied by the helper"); return; }
        Status("Waiting for UAC approval… (install the helper to skip this)");
        var exe = Environment.ProcessPath!;
        var args = cap == 0 ? new[] { "--gpu-reset" } : new[] { "--gpu-lock", "0", cap.ToString() };
        Status(await Task.Run(() => Elevation.RunElevated(exe, args)));
    }

    async Task HelperAsync(string verb)
    {
        string spark = Path.Combine(AppContext.BaseDirectory, "spark.exe");
        if (!File.Exists(spark)) { Status("spark.exe not found next to SparkHelper.exe (use the published build)"); return; }
        Status("Waiting for UAC approval…");
        Status((await Task.Run(() => Elevation.RunElevated(spark, new[] { "service", verb }))).Replace(Environment.NewLine, " | "));
        Reload();
    }

    void Status(string text) { _status.Text = $"{DateTime.Now:HH:mm:ss}  {text}"; _main.Status(text); }
}
