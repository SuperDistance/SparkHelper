using System.Windows.Forms.Automation;
using SparkHelper.Core;
using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;
using SparkHelper.Core.Service;
using SparkHelper.Core.Tuning;

namespace SparkHelper.App;

/// <summary>Two-column tuning and settings window for CPU, GPU, display, fan, system and battery.</summary>
internal sealed class AdvancedForm : Form
{
    readonly MainForm _main;
    AppConfig Cfg => _main.Cfg;
    readonly ToolTip _tips = Theme.NewToolTip();
    /// <summary>Layout in 96-dpi units: two columns of <see cref="ColW"/> with <see cref="Pad"/> around and 24 between.</summary>
    const int Pad = 16, ColW = 380;
    FlatButton _helperInstall = null!;
    bool _loading, _tuningBusy, _thermalBusy;
    int _thermalReadbackVersion;
    string? _thermalProviderId;

    TrackBar _maxAc = null!, _maxDc = null!, _epp = null!;
    Label _maxAcLbl = null!, _maxDcLbl = null!, _eppLbl = null!, _gpuProfile = null!, _helperLbl = null!, _coolLbl = null!, _fanProfile = null!, _batLbl = null!, _status = null!;
    ComboBox _boost = null!, _coolAc = null!, _coolDc = null!, _thermalPreset = null!;
    Label _thermalPresetStatus = null!;
    FlatButton _thermalExperimental = null!;
    bool _gpuCapAvailable;
    NumericUpDown _freq = null!, _gpuMax = null!;
    PillToggle _refresh = null!, _startup = null!, _stall = null!, _osd = null!, _csv = null!, _keepDisplay = null!, _noSleep = null!, _gpuFirst = null!, _ecoSync = null!;

    public AdvancedForm(MainForm main)
    {
        _main = main;
        AutoScaleMode = AutoScaleMode.None;
        Text = "SparkHelper — Tuning & settings";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        AutoScroll = true;
        MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        BackColor = Theme.Bg; ForeColor = Theme.Fg;
        Font = new Font("Segoe UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(2 * Pad + 2 * ColW + 24, 722);
        Icon = main.Icon;
        BuildUi();
        Theme.DescribeAll(_tips, this);   // every explanation written for screen readers is a tooltip too
        float dpi = DeviceDpi / 96f;
        if (dpi > 1.01f) Scale(new SizeF(dpi, dpi));
        Reload();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ActiveControl = null;
        var area = Screen.FromControl(this).WorkingArea;
        int width = Width + (Height > area.Height ? SystemInformation.VerticalScrollBarWidth : 0);
        Size = new Size(Math.Min(width, area.Width), Math.Min(Height, area.Height));
        Location = new Point(Math.Clamp(Left, area.Left, area.Right - Width), Math.Clamp(Top, area.Top, area.Bottom - Height));
    }

    /// <summary>Esc closes the window.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Theme.IsEscape(keyData) && ActiveControl is not ComboBox { DroppedDown: true }) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tips.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Enter in a number box presses the button that applies it.</summary>
    static void ApplyOnEnter(NumericUpDown box, Button apply) => box.KeyDown += (_, e) =>
    {
        if (e.KeyCode != Keys.Enter) return;
        e.Handled = e.SuppressKeyPress = true;
        box.Validate();
        apply.PerformClick();
    };

    /// <summary>Windows' names for the processor boost modes, in words.</summary>
    static string BoostName(string mode) => mode switch
    {
        nameof(BoostMode.Disabled) => "Off",
        nameof(BoostMode.Enabled) => "On",
        nameof(BoostMode.Aggressive) => "Aggressive (fastest)",
        nameof(BoostMode.EfficientEnabled) => "Efficient",
        nameof(BoostMode.EfficientAggressive) => "Efficient aggressive",
        nameof(BoostMode.AggressiveAtGuaranteed) => "Aggressive at guaranteed",
        nameof(BoostMode.EfficientAggressiveAtGuaranteed) => "Efficient aggressive at guaranteed",
        _ => mode,
    };

    static string EnergyPreference(int value) => $"{value} · {(value <= 20 ? "performance" : value >= 70 ? "efficiency" : "balanced")}";

    T Add<T>(T c, int x, int y, int w, int h) where T : Control { c.SetBounds(x, y, w, h); Controls.Add(c); return c; }
    Label Text9(string t, int x, int y, int w, int h = 18, bool dim = false) =>
        Add(new Label { Text = t, UseMnemonic = false, ForeColor = dim ? Theme.Dim : Theme.Fg, BackColor = Theme.Bg, AutoSize = false, Font = new Font("Segoe UI", dim ? 8f : 9f) }, x, y, w, h);

    /// <summary>Apply once the user lets go: mouse release, or the end of a keyboard change (arrows, PgUp/PgDn, Home/End).</summary>
    void OnRelease(TrackBar tb, Action apply)
    {
        bool changed = false;
        void Go() { if (_loading || !changed) return; changed = false; apply(); }
        tb.MouseUp += (_, _) => Go();
        tb.KeyUp += (_, _) => Go();
        tb.LostFocus += (_, _) => Go();
        tb.ValueChanged += (_, _) => changed = !_loading;
    }

    (TrackBar, Label) Slider(string title, int x, int y, int w, int min, int max, int valueWidth = 50)
    {
        var name = Text9(title, x, y, w - valueWidth);
        var val = Add(new Label { ForeColor = Theme.Accent, BackColor = Theme.Bg, TextAlign = ContentAlignment.TopRight, AutoSize = false }, x + w - valueWidth, y, valueWidth, 18);
        var tb = Add(new TrackBar { AccessibleName = title, AccessibleDescription = "Applies on release until the next profile switch.",
            Minimum = min, Maximum = max, TickStyle = TickStyle.None, BackColor = Theme.Bg, AutoSize = false }, x - 4, y + 18, w + 8, 26);
        tb.Tag = name;   // for the "i" that Info() puts after the title
        return (tb, val);
    }

    void BuildUi()
    {
        const int L = Pad, CW = ColW, R = L + CW + 24;
        // ---------------- CPU (left)
        Add(new Caption("CPU"), L, 14, 200, 16);
        (_maxAc, _maxAcLbl) = Slider("Max processor state — plugged in", L, 34, CW, 30, 100);
        (_maxDc, _maxDcLbl) = Slider("Max processor state — battery", L, 84, CW, 30, 100);
        _maxAc.ValueChanged += (_, _) => _maxAcLbl.Text = $"{_maxAc.Value}%";
        _maxDc.ValueChanged += (_, _) => _maxDcLbl.Text = $"{_maxDc.Value}%";
        _maxAc.AccessibleDescription = _maxDc.AccessibleDescription =
            "The highest share of its top speed the processor may use. 100% is no limit. Applies on release until the next profile switch.";
        OnRelease(_maxAc, () => Apply(PowerControl.SetCpuMax(true, (uint)_maxAc.Value), $"Max processor state (plugged in) {_maxAc.Value}%"));
        OnRelease(_maxDc, () => Apply(PowerControl.SetCpuMax(false, (uint)_maxDc.Value), $"Max processor state (battery) {_maxDc.Value}%"));
        (_epp, _eppLbl) = Slider("Energy preference — plugged in", L, 134, CW, 0, 100, valueWidth: 120);
        _epp.AccessibleDescription = "How strongly the processor favors speed over saving energy: 0 is fastest, 100 saves the most. Applies on release until the next profile switch.";
        _epp.ValueChanged += (_, _) => _eppLbl.Text = EnergyPreference(_epp.Value);
        OnRelease(_epp, () => Apply(PowerControl.SetEpp(true, (uint)_epp.Value, false) | PowerControl.SetEpp(true, (uint)_epp.Value, true), $"Energy preference (plugged in) {_epp.Value}"));

        var boostTitle = Text9("Boost policy", L, 192, 120);
        _boost = Add(new ComboBox { AccessibleName = "CPU boost policy",
            AccessibleDescription = "How eagerly the processor goes above its base speed. Aggressive is fastest; the Efficient modes boost only when it pays off. Applies on selection until the next profile switch.",
            DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Fg,
            FormattingEnabled = true, DropDownWidth = CW }, L + 130, 189, CW - 130, 24);
        _boost.Format += (_, e) => { if (e.ListItem is string name) e.Value = BoostName(name); };
        _boost.Items.AddRange(Enum.GetNames<BoostMode>());
        _boost.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _boost.SelectedItem is not string s) return;
            var bm = Enum.Parse<BoostMode>(s);
            Apply(PowerControl.SetBoost(true, bm) | PowerControl.SetBoost(false, bm), $"Boost policy {BoostName(s)}");
        };
        var freqTitle = Text9("Frequency cap, plugged in (MHz)", L, 224, 230);
        _freq = Add(new NumericUpDown { AccessibleName = "CPU frequency cap, plugged in (MHz)", AccessibleDescription = "The highest clock speed the processor cores may reach while plugged in. A lower cap cuts power and heat, mostly in light use. 0 removes the cap. Use Apply frequency cap to save it to Windows until the next profile switch.",
            Minimum = 0, Maximum = 6000, Increment = 100, BackColor = Theme.Card, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle }, L + CW - 94, 221, 94, 24);
        var fApply = Add(new FlatButton { Text = "Apply frequency cap" }, L, 250, CW, 28);
        fApply.Click += (_, _) => Apply(PowerControl.SetCpuFreqMax(true, (uint)_freq.Value), $"CPU frequency cap (plugged in) {(_freq.Value == 0 ? "none" : $"{_freq.Value} MHz")}");
        ApplyOnEnter(_freq, fApply);
        Text9("Sliders apply on release, boost on selection and the frequency cap on Apply (0 removes it). CPU changes last until the next profile switch.", L, 284, CW, 46, dim: true);

        // ---------------- Battery (left, bottom)
        Add(new Caption("Battery"), L, 338, 200, 16);
        _batLbl = Text9("", L, 356, CW, 54, dim: true);
        var drain = Add(new FlatButton { Text = "How to measure drain per profile" }, L, 414, CW, 28);
        drain.Click += (_, _) => MessageBox.Show(this, "Unplug the charger, leave the laptop idle, then run:\n\n  spark draintest\n\nIt applies each profile, waits for it to settle and measures system draw with the battery fuel gauge only.", "Drain test", MessageBoxButtons.OK, MessageBoxIcon.Information);

        // ---------------- Sustained performance (left, bottom)
        Add(new Caption("Sustained performance"), L, 460, 250, 16);
        Text9("Why GPU power drops after a few minutes, NVPCF health, power history, and an opt-in guarded controller.", L, 478, CW, 30, dim: true);
        var sus = Add(new FlatButton { Text = "Sustained performance…" }, L, 512, CW, 28);
        sus.Click += (_, _) => _main.OpenSustained();

        // ---------------- GPU (right)
        Add(new Caption("GPU"), R, 14, 200, 16);
        var caps = GpuTuning.Capabilities();
        Text9($"Driver support · power limit {(caps.PowerLimit ? "available" : "not exposed")} · clock offsets {(caps.OffsetsUnlocked ? "available" : "locked")} · voltage control {(caps.VoltageControl ? "available" : "not exposed")}", R, 30, CW, 30, dim: true);
        const string clockLabel = "GPU graphics clock cap (MHz)";
        var gpuTitle = Text9(clockLabel, R, 65, 230);
        bool driverRange = caps.ClockLock && caps.MaxMHz > 0 && caps.MinMHz <= caps.MaxMHz;
        _gpuMax = Add(new NumericUpDown { AccessibleName = clockLabel, AccessibleDescription = "The highest clock the GPU may use. A lower cap reduces GPU power and heat under load, and speed with it. Apply clock cap saves it to the selected profile and requests the change through the tuning helper or an administrator prompt.",
            Minimum = driverRange ? caps.MinMHz : 208, Maximum = driverRange ? caps.MaxMHz : 3003, Increment = 100,
            BackColor = Theme.Card, ForeColor = Theme.Fg, BorderStyle = BorderStyle.FixedSingle }, R + CW - 94, 62, 94, 24);
        _gpuProfile = Text9("", R, 89, CW, dim: true);
        var cap = Add(new FlatButton { Text = "Apply clock cap", Primary = true }, R, 111, (CW - 10) / 2, 28);
        cap.Click += async (_, _) => await RunTuningAsync(() => SetGpuCapAsync((uint)_gpuMax.Value));
        var uncap = Add(new FlatButton { Text = "Remove clock cap" }, R + (CW - 10) / 2 + 10, 111, (CW - 10) / 2, 28);
        uncap.Click += async (_, _) => await RunTuningAsync(() => SetGpuCapAsync(0));
        ApplyOnEnter(_gpuMax, cap);
        // The cap is an NVML call: without an NVIDIA GPU there is nothing to cap, so the controls say so instead of failing later.
        _gpuCapAvailable = caps.GpuPresent;
        _gpuMax.Enabled = cap.Enabled = uncap.Enabled = _gpuCapAvailable;
        _helperLbl = Text9("", R, 149, CW - 178, 18);
        _helperLbl.AutoEllipsis = true;
        _helperInstall = Add(new FlatButton { Text = "Install helper",
            AccessibleDescription = "Installs (or updates) a scheduled task that applies GPU and fan settings with administrator rights, so profile switches need no prompt. Asks for administrator approval once." }, R + CW - 174, 143, 94, 28);
        _helperInstall.Click += async (_, _) => await RunTuningAsync(() => HelperAsync("install"));
        var rem = Add(new FlatButton { Text = "Remove", AccessibleName = "Remove tuning helper",
            AccessibleDescription = "Removes the scheduled task and its copy of spark.exe. Asks for administrator approval." }, R + CW - 74, 143, 74, 28);
        rem.Click += async (_, _) => await RunTuningAsync(() => HelperAsync("uninstall"));
        Text9("The helper waits for stable power before applying GPU and fan changes. It rechecks tuning at logon, resume and power-source changes without UAC prompts.", R, 176, CW, 44, dim: true);

        // ---------------- Display & fan (right)
        Add(new Caption("Display & fan"), R, 226, 200, 16);
        _refresh = Add(new PillToggle { Text = "Auto refresh rate", AccessibleDescription = "Applies the next time a profile is applied. Targets 60 Hz in Battery Saver and the highest rate in other profiles." }, R, 244, CW, 28);
        _refresh.CheckedChanged += (_, _) => SavePreference(_refresh, (c, on) => c.AutoRefreshRate = on,
            "Starts with the next profile application. Display changes can trigger driver stalls.", "The current refresh rate stays in use.");
        Text9("On the next profile application, target 60 Hz in Battery Saver and the highest refresh rate in other profiles.", R, 276, CW, 30, dim: true);
        _coolLbl = Text9("", R, 308, CW, dim: true);
        _fanProfile = Text9("", R, 330, CW);
        int pw = (CW - 8) / 2;
        _coolAc = CoolingChoice("Plugged in", R, pw, ac: true);
        _coolDc = CoolingChoice("On battery", R + pw + 8, pw, ac: false);
        var presetTitle = Text9("Saved thermal preset", R, 399, 149);
        _thermalPreset = Add(new ComboBox { AccessibleName = "Saved firmware thermal preset",
            AccessibleDescription = "The firmware's own fan and power mode for the selected profile, such as Performance or Quiet. Saves to that profile and asks the firmware to switch.",
            DisplayMember = nameof(ThermalPreset.Label), DropDownWidth = CW,
            DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Fg }, R + 152, 396, CW - 152, 24);
        // Shown in place of the list on a laptop the firmware provider was not validated on, until the user opts in.
        _thermalExperimental = Add(new FlatButton { Text = "Enable (experimental)…", Visible = false,
            AccessibleName = "Enable experimental firmware thermal presets" }, R + 152, 394, CW - 152, 28);
        _thermalExperimental.Click += (_, _) =>
        {
            if (ThermalPresetRegistry.BuiltIn.Experimental() is not { Enabled: false } experimental) { ReloadCooling(); return; }
            if (MessageBox.Show(this,
                    experimental.Reason + "\n\nEnabling this lets SparkHelper read and write the firmware thermal preset on this laptop. " +
                    "A preset can change the fan curve and the power limits, and nobody has checked what each one does on this model. " +
                    "Turn it off again with 'spark fan experimental off'.\n\nEnable experimental firmware thermal presets?",
                    "Experimental firmware thermal presets", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            Status(ModeManager.SetExperimentalThermalPresets(true), warning: true);
            _main.Cfg = AppConfig.Load();
            ReloadCooling();
        };
        _thermalPresetStatus = Text9("", R, 423, CW, 42, dim: true);
        _thermalPresetStatus.AutoEllipsis = true;
        _thermalPreset.SelectionChangeCommitted += async (_, _) =>
        {
            if (_thermalBusy || _thermalPreset.SelectedItem is not ThermalPreset want || _thermalProviderId is not string providerId) return;
            string profile = Cfg.CurrentMode;
            if (want.Warning is string warning &&
                MessageBox.Show(this, warning + $"\n\nUse {want.Label} for the {profile} profile?",
                    "Firmware thermal preset", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                ReloadCooling();
                return;
            }
            await SaveThermalPresetAsync(new(providerId, want.Id), want.Label, profile);
        };

        // ---------------- System (right)
        Add(new Caption("System"), R, 473, 200, 16);
        _startup = Add(new PillToggle { Text = "Start with Windows", AccessibleDescription = "Starts SparkHelper in the notification area when you sign in." }, R, 491, pw, 28);
        _startup.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            bool on = _startup.Checked;
            try
            {
                Startup.Set(on);
                Status(on ? "SparkHelper will start at the next Windows sign-in." : "Automatic start at Windows sign-in is off.");
            }
            catch (Exception ex) { _startup.SetQuiet(!on); Status(ex.Message, warning: true); }
        };
        _stall = Add(new PillToggle { Text = "Driver stall alerts", AccessibleDescription = "Shows a notification when Windows records a display-driver stall (a moment of frozen or black screen), so it is not mistaken for SparkHelper. 'spark events' lists them." }, R + pw + 8, 491, pw, 28);
        _stall.CheckedChanged += (_, _) => SavePreference(_stall, (c, on) => c.StallAlerts = on);
        _osd = Add(new PillToggle { Text = "On-screen notices", AccessibleDescription = "Briefly shows the profile name on screen after a profile switch." }, R, 525, pw, 28);
        _osd.CheckedChanged += (_, _) => SavePreference(_osd, (c, on) => c.ShowOsd = on);
        _csv = Add(new PillToggle { Text = "Log sensors to CSV", AccessibleDescription = "While on, writes the dashboard readings once a second to a CSV file in the logs folder next to config.json. Stops when SparkHelper exits." }, R + pw + 8, 525, pw, 28);
        _csv.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            try
            {
                _main.ToggleCsv(_csv.Checked);
                var path = (_main.Csv?.BaseStream as FileStream)?.Name;
                Status(path is null ? "Sensor CSV logging stopped." : $"Logging sensors to {path}");
            }
            catch (Exception ex) { _csv.SetQuiet(_main.Csv is not null); Status($"CSV logging failed · {ex.Message}", warning: true); }
        };
        var cfgBtn = Add(new FlatButton { Text = "Open config folder" }, R, 559, pw, 28);
        cfgBtn.Click += (_, _) =>
        {
            try
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppConfig.Folder) { UseShellExecute = true });
                Status("Opened the SparkHelper config folder.");
            }
            catch (Exception ex) { Status(ex.Message, warning: true); }
        };
        var nvBtn = Add(new FlatButton { Text = "Open NVIDIA app" }, R + pw + 8, 559, pw, 28);
        nvBtn.Click += (_, _) =>
        {
            try
            {
                if (Core.Memory.UnifiedMemory.OpenNvidiaApp()) Status("Opened NVIDIA app.");
                else Status("NVIDIA app is unavailable.", warning: true);
            }
            catch (Exception ex) { Status(ex.Message, warning: true); }
        };
        int half = (CW - 8) / 2;
        _keepDisplay = Add(new PillToggle { Text = "Screen on: GPU busy", AccessibleDescription = "Keep the screen on while the GPU is busy. Can prevent a driver crash on wake (bug check 0x19C)." }, R, 593, half, 28);
        _keepDisplay.CheckedChanged += (_, _) => SavePreference(_keepDisplay, (c, on) => c.KeepDisplayOnGpuBusy = on);
        _noSleep = Add(new PillToggle { Text = "No sleep: GPU busy", AccessibleDescription = "On AC while the GPU is busy, the power button and lid do nothing, so the laptop does not sleep mid-job (a standby under CUDA load hung Windows, bug check 0x14F). Restored when the GPU is idle." }, R + half + 8, 593, half, 28);
        _noSleep.CheckedChanged += (_, _) => SavePreference(_noSleep, (c, on) => c.NoSleepOnGpuBusy = on);
        _gpuFirst = Add(new PillToggle { Text = "GPU first: GPU busy", AccessibleDescription = "While the GPU is busy, the CPU's energy preference goes to 100 (most efficient), so the GPU gets more of the power budget the two share. Helps GPU jobs that need little CPU; can slow CPU-heavy ones. On an MSI Prestige N16 it gave the GPU about 8 W more. Restored a minute after the GPU goes idle." }, R, 627, half, 28);
        _gpuFirst.CheckedChanged += (_, _) => SavePreference(_gpuFirst, (c, on) => c.GpuFirst = on);
        Text9(string.IsNullOrEmpty(Cfg.CycleHotkey) ? "" : $"{Cfg.CycleHotkey} cycles profiles · edit CycleHotkey in config.json", R, 661, CW, 18, dim: true);
        Add(new Caption("BACKGROUND APPS"), L, 578, 200, 16);
        _ecoSync = Add(new PillToggle { Text = "Efficiency mode: OneDrive", AccessibleDescription = "Keeps OneDrive and its sync service in Windows Efficiency mode (efficiency cores, low clocks). Syncing still runs, a little slower. On the tested laptop a busy OneDrive held a performance core and cost about 15 W. `spark efficiency add NAME` adds other apps." }, L, 598, CW, 28);
        _ecoSync.CheckedChanged += (_, _) =>
        {
            string[] names = Core.Power.BackgroundEfficiency.Suggested;
            SavePreference(_ecoSync, (c, on) =>
            {
                c.EfficiencyApps.RemoveAll(e => names.Contains(e, StringComparer.OrdinalIgnoreCase));
                if (on) c.EfficiencyApps.AddRange(names);
            });
            bool on = _ecoSync.Checked;
            _ = Task.Run(() => { try { if (on) Core.Power.BackgroundEfficiency.Apply(names); else Core.Power.BackgroundEfficiency.Clear(names); } catch { } });
        };
        // The build, for bug reports and to tell an updated app from an old tuning helper.
        var about = Text9($"SparkHelper {AppVersion}", L, 548, CW - 158, 18, dim: true);
        about.AccessibleDescription = "The version of this build. Include it in bug reports.";
        var update = Add(new FlatButton { Text = "Check for updates…", AccessibleDescription = "Compares this build with the latest release on GitHub and offers to install a newer one." }, L + CW - 150, 543, 150, 26);
        update.Click += (_, _) => _main.OpenUpdate();

        // Two lines, and the whole text in the tooltip: results such as the helper's answer are longer than one line.
        _status = Add(new Label { ForeColor = Theme.Fg, BackColor = Theme.Bg, Font = new Font("Segoe UI", 8.5f),
            AutoSize = false, AutoEllipsis = true, UseMnemonic = false, LiveSetting = AutomationLiveSetting.Polite, AccessibleName = "Status" }, L, 682, 2 * CW + 24, 34);

        // Every option carries an "i": its description is one hover away, and visibly so.
        foreach (var slider in new[] { _maxAc, _maxDc, _epp }) Info((Label)slider.Tag!, slider);
        Info(boostTitle, _boost);
        Info(freqTitle, _freq);
        Info(gpuTitle, _gpuMax);
        Info(presetTitle, _thermalPreset);
        foreach (var toggle in new[] { _refresh, _startup, _stall, _osd, _csv, _keepDisplay, _noSleep, _gpuFirst, _ecoSync }) toggle.ShowInfo = true;
    }

    /// <summary>
    /// How far below a label's top its 15-unit "i" starts, so the circle's centre sits on the middle of the label's
    /// letters (between the top of a capital and the baseline). Measured on screen: 2 for the 9 pt titles, 0 for the
    /// 8 pt ones.
    /// </summary>
    static int InfoOffset(Font font) => font.SizeInPoints >= 8.75f ? 2 : 0;

    /// <summary>
    /// Puts an "i" after an option's label. Hovering or clicking it shows the option's description, the same text a
    /// screen reader gets from the option itself.
    /// </summary>
    void Info(Label title, Control option)
    {
        if (string.IsNullOrWhiteSpace(option.AccessibleDescription)) return;
        // The layout is in 96-dpi units until the constructor scales it; the text is measured at the screen's dpi.
        // The label pads its text, and a label one pixel too narrow wraps its last word out of sight: leave room.
        int text = (int)Math.Ceiling(TextRenderer.MeasureText(title.Text, title.Font, Size.Empty, TextFormatFlags.NoPrefix).Width / (DeviceDpi / 96f));
        title.Width = Math.Min(title.Width, text + 8);
        string description = Theme.Wrap(option.AccessibleDescription);
        var dot = Add(new InfoDot { AccessibleName = $"About {option.AccessibleName ?? title.Text}", AccessibleDescription = option.AccessibleDescription },
            title.Right, title.Top + InfoOffset(title.Font), 15, 15);
        dot.Click += (_, _) => _tips.Show(description, dot, dot.Width + 6, 0, _tips.AutoPopDelay);
    }

    ComboBox CoolingChoice(string label, int x, int width, bool ac)
    {
        var title = Text9(label, x, 350, width, dim: true);
        var choice = Add(new ComboBox { AccessibleName = $"Cooling policy, {label}", AccessibleDescription = "Saves to the active profile and applies to Windows immediately.",
            DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Fg }, x, 368, width, 24);
        choice.AccessibleDescription = "Active speeds the fan up before slowing the processor. Passive slows the processor first and keeps the fan quieter. Windows default uses the setting Windows had when SparkHelper first ran. " +
            "Saves to the active profile and applies to Windows immediately.";
        Info(title, choice);
        choice.Items.AddRange(new object[] { "Windows default", "Active", "Passive" });
        choice.SelectionChangeCommitted += (_, _) =>
        {
            var policy = choice.SelectedIndex switch { 1 => CoolingPolicy.Active, 2 => CoolingPolicy.Passive, _ => (CoolingPolicy?)null };
            try { Status(ModeManager.SaveCoolingPolicy(ac, policy, Cfg.CurrentMode)); }
            catch (Exception ex) { Status(ex.Message, warning: true); }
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
        _coolLbl.Text = $"Display {DisplayRefresh.CurrentHz} Hz (max {DisplayRefresh.AvailableHz().DefaultIfEmpty(60).Max()})";
        ReloadThermalPreset(Cfg.Suspended ? null : mode);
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

    void ReloadThermalPreset(ModeProfile? mode)
    {
        var registry = ThermalPresetRegistry.BuiltIn;
        var local = registry.Resolve(null);
        var experimental = registry.Experimental();
        int version = ++_thermalReadbackVersion;
        _thermalProviderId = local.Provider?.Id;
        _thermalPreset.Items.Clear();
        bool needsOptIn = local.Status == ThermalPresetResolutionStatus.ExperimentalNotEnabled;
        _thermalExperimental.Visible = needsOptIn;
        _thermalPreset.Visible = !needsOptIn;
        _thermalPreset.Enabled = !_thermalBusy && mode is not null && local.Provider is not null && !needsOptIn;
        if (needsOptIn || local.Provider is not { } provider)
        {
            _thermalPresetStatus.Text = local.Message;
            return;
        }

        _thermalPreset.Items.AddRange(provider.Presets.Cast<object>().ToArray());
        var saved = mode is null ? null : registry.Resolve(mode.ThermalPreset);
        _thermalPreset.SelectedItem = saved?.Preset;
        string suffix = (experimental is { Enabled: true } ? " · experimental on this model" : "") + (saved is { Preset: null } ? $"\n{saved.Message}" : "");
        if (!Elevation.IsElevated)
        {
            _thermalPresetStatus.Text = $"{provider.Label} · run elevated to read the live preset{suffix}";
            return;
        }

        _thermalPresetStatus.Text = $"{provider.Label} · reading live preset…{suffix}";
        _ = RefreshThermalReadbackAsync(registry, provider.Label, suffix, version);
    }

    async Task RefreshThermalReadbackAsync(ThermalPresetRegistry registry, string providerLabel, string suffix, int version)
    {
        var live = await Task.Run(registry.ReadCurrent);
        if (IsDisposed || version != _thermalReadbackVersion) return;
        _thermalPresetStatus.Text = $"{providerLabel} · live {live?.Label ?? "preset unavailable"}{suffix}";
    }

    internal void Reload()
    {
        _loading = true;
        try
        {
            _maxAc.Value = (int)Math.Clamp(PowerControl.GetCpuMax(true) ?? 100, 30, 100); _maxAcLbl.Text = $"{_maxAc.Value}%";
            _maxDc.Value = (int)Math.Clamp(PowerControl.GetCpuMax(false) ?? 100, 30, 100); _maxDcLbl.Text = $"{_maxDc.Value}%";
            _epp.Value = (int)Math.Clamp(PowerControl.GetEpp(true, true) ?? 30, 0, 100); _eppLbl.Text = EnergyPreference(_epp.Value);
            _boost.SelectedItem = (PowerControl.GetBoost(true) ?? BoostMode.Aggressive).ToString();
            _freq.Value = Math.Min(_freq.Maximum, PowerControl.GetCpuFreqMax(true) ?? 0);
            ReloadGpuClock();
            bool helperInstalled = TuningHelper.IsInstalled;
            // The helper is a copy of spark.exe from the day it was installed: after an update of SparkHelper it has to
            // be installed again, and until now nothing said so.
            bool helperOld = helperInstalled && TuningHelper.UpdateAvailable();
            _helperLbl.Text = !helperInstalled ? "Helper not installed" : helperOld ? "Helper is an older build" : "Tuning helper installed";
            _helperLbl.ForeColor = helperInstalled && !helperOld ? Theme.Fg : Theme.Warn;
            _helperInstall.Text = !helperInstalled ? "Install helper" : helperOld ? "Update helper" : "Reinstall";
            _helperInstall.Primary = helperOld;
            _helperInstall.Invalidate();
            _tips.SetToolTip(_helperLbl, !helperInstalled ? Theme.Wrap("Without the helper, profile GPU caps and firmware fan modes need an administrator prompt each time, and nothing is re-applied at logon or after sleep.")
                : helperOld ? Theme.Wrap($"The installed helper is {TuningHelper.InstalledVersion}; this app is {AppVersion}. Fixes on the helper's side take effect after Update helper.")
                : $"Installed helper: {TuningHelper.InstalledVersion}");
            _refresh.SetQuiet(Cfg.AutoRefreshRate);
            ReloadCooling();
            _startup.SetQuiet(Startup.IsEnabled);
            _stall.SetQuiet(Cfg.StallAlerts);
            _osd.SetQuiet(Cfg.ShowOsd);
            _keepDisplay.SetQuiet(Cfg.KeepDisplayOnGpuBusy);
            _noSleep.SetQuiet(Cfg.NoSleepOnGpuBusy);
            _gpuFirst.SetQuiet(Cfg.GpuFirst);
            _ecoSync.SetQuiet(Core.Power.BackgroundEfficiency.Suggested.All(n => Cfg.EfficiencyApps.Contains(n, StringComparer.OrdinalIgnoreCase)));
            _csv.SetQuiet(_main.Csv is not null);
            var bh = BatteryInfo.Read();
            _batLbl.Text = bh is null ? "No battery information." :
                $"Health {bh.HealthPct:0}% · {bh.FullChargeWh:0.0} of {bh.DesignWh:0.0} Wh design · {bh.Cycles} cycles · {bh.Chemistry}\n" +
                $"Recent AC/battery changes (1 h): {Core.Diagnostics.EventReport.PowerSourceChanges(TimeSpan.FromHours(1))} — many in a short time suggest a loose USB-C cable or charger.";
        }
        finally { _loading = false; }
    }

    void ReloadGpuClock()
    {
        var profile = Cfg.Find(Cfg.CurrentMode);
        var cap = profile?.GpuMaxClockMHz;
        _gpuMax.Value = cap is uint mhz && mhz > 0 ? Math.Clamp(mhz, _gpuMax.Minimum, _gpuMax.Maximum) : _gpuMax.Maximum;
        if (!_gpuCapAvailable) { _gpuProfile.Text = "No NVIDIA GPU answers through NVML here, so there is no clock to cap."; return; }
        _gpuProfile.Text = profile is null ? "Select a profile to save a cap. You can also apply a one-time cap."
            : $"{profile.Name} · {(cap is null ? "no saved clock setting" : cap == 0 ? "saved as uncapped" : $"saved cap {cap} MHz")}";
    }

    static string AppVersion => System.Reflection.CustomAttributeExtensions
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(AdvancedForm).Assembly)?.InformationalVersion is string v
        ? (v.IndexOf('+') is int plus and > 0 ? $"{v[..plus]} ({v[(plus + 1)..Math.Min(v.Length, plus + 8)]})" : v) : "(unknown build)";

    void Apply(uint status, string what) => Status(status == 0
        ? $"Applied to Windows · {what}"
        : $"{what} failed (Windows error 0x{status:X})", warning: status != 0);

    void SavePreference(PillToggle toggle, Action<AppConfig, bool> save, string? onTiming = null, string? offTiming = null)
    {
        if (_loading) return;
        bool on = toggle.Checked;
        try
        {
            _main.Cfg = AppConfig.Update(c => save(c, on));
            string? timing = on ? onTiming : offTiming;
            Status($"{toggle.Text} {(on ? "on" : "off")}. {timing}".TrimEnd());
        }
        catch (Exception ex)
        {
            toggle.SetQuiet(!on);
            Status($"Could not save {toggle.Text.ToLowerInvariant()} · {ex.Message}", warning: true);
        }
    }

    async Task SaveThermalPresetAsync(ThermalPresetSelection selection, string label, string profile)
    {
        _thermalBusy = true;
        _thermalPreset.Enabled = false;
        Status($"Saving firmware thermal preset {label}…");
        try
        {
            var asked = DateTime.Now;
            var result = await Task.Run(() => ModeManager.SaveThermalPresetWithResult(AppConfig.Load(), selection, profile));
            Status(result.Status == ProfileStepStatus.Queued ? result.Message + ". Waiting for the tuning helper…" : result.Message,
                warning: result.Status is ProfileStepStatus.Skipped or ProfileStepStatus.Failed);
            if (result.Status == ProfileStepStatus.Queued) _ = ShowHelperResultAsync(asked, result.Message);
        }
        catch (Exception ex) { Status(ex.Message, warning: true); }
        finally
        {
            _thermalBusy = false;
            _main.Cfg = AppConfig.Load();
            if (!IsDisposed) ReloadCooling();
        }
    }

    async Task RunTuningAsync(Func<Task> request)
    {
        if (_tuningBusy) return;
        _tuningBusy = true;
        try { await request(); }
        catch (Exception ex) { Status(ex.Message, warning: true); }
        finally { _tuningBusy = false; }
    }

    async Task SetGpuCapAsync(uint cap)
    {
        string currentMode = Cfg.CurrentMode;
        string? profile = Cfg.Find(currentMode)?.Name;
        string saved = profile is null ? "" : $"Saved to {profile}. ";
        string what = cap == 0 ? "GPU clock reset" : $"GPU clock cap {cap} MHz";
        if (profile is not null)
        {
            _main.Cfg = AppConfig.Update(c =>
            {
                if (c.Suspended || !string.Equals(profile, c.CurrentMode, StringComparison.OrdinalIgnoreCase) || c.Find(profile) is not { } mode)
                    throw new InvalidOperationException(Program.StaleGpuRequest);
                mode.GpuMaxClockMHz = cap;
            });
            ReloadGpuClock();
            Status($"{saved}Requesting {what.ToLowerInvariant()}…");
            var asked = DateTime.Now;
            if (await Task.Run(TuningHelper.TriggerApply))
            {
                Status($"{saved}{what} queued. Waiting for the tuning helper…");
                _ = ShowHelperResultAsync(asked, $"{saved}{what} queued through the tuning helper");
                return;
            }
        }
        if (!Program.IsCurrentGpuRequest(currentMode, cap))
        {
            _main.Cfg = AppConfig.Load();
            if (!IsDisposed) ReloadGpuClock();
            Status($"{saved}{Program.StaleGpuRequest}", warning: true);
            return;
        }
        Status($"{saved}Waiting for Windows elevation to change the GPU clock cap…");
        var exe = Environment.ProcessPath!;
        string profileArg = Program.GpuProfileArg + currentMode;
        string[] args = cap == 0 ? ["--gpu-reset", profileArg]
            : ["--gpu-lock", "0", cap.ToString(), profileArg];
        string result = await Task.Run(() => Elevation.RunElevated(exe, args));
        Status(saved + result, warning: result == Program.StaleGpuRequest);
    }

    /// <summary>
    /// A queued change used to end at "see the log for the result". The helper answers within about 10 s on AC (it waits
    /// for a stable power source first): show what it did, or say where to look when it takes longer.
    /// </summary>
    async Task ShowHelperResultAsync(DateTime asked, string queued)
    {
        // Not awaited by the caller, so the controls stay usable while the helper works. The answer is shown only if
        // nothing else has been reported in the meantime.
        int shown = _statusSeq;
        string? result;
        try { result = await TuningHelper.WaitForRunAsync(asked, TimeSpan.FromSeconds(ModeManager.OnAc() ? 30 : 75)); }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine($"helper result: {e.Message}"); return; }
        if (IsDisposed || shown != _statusSeq) return;
        if (result is null) Status(queued + @". No answer yet: see logs\tuning-helper.log or 'spark service status'.", warning: true);
        else Status($"Tuning helper: {result}", warning: result.Contains("error", StringComparison.OrdinalIgnoreCase) || result.Contains("failed", StringComparison.OrdinalIgnoreCase));
    }

    async Task HelperAsync(string verb)
    {
        string spark = Path.Combine(AppContext.BaseDirectory, "spark.exe");
        if (!File.Exists(spark)) { Status("Use the published build with spark.exe next to SparkHelper.exe.", warning: true); return; }
        Status("Waiting for administrator approval…");
        string output = await Task.Run(() => Elevation.RunElevated(spark, new[] { "service", verb }));
        if (IsDisposed) return;
        Reload();
        // The raw output names files and task triggers. Say what happened; the details stay in the tooltip.
        bool installed = TuningHelper.IsInstalled;
        string detail = output.Replace(Environment.NewLine, " · ").Trim();
        if (verb == "install" && installed && output.StartsWith("Installed", StringComparison.Ordinal))
            Status("Tuning helper installed. It applies GPU caps and fan presets at sign-in, after sleep and on profile switches.", detail: detail);
        else if (verb == "uninstall" && !installed)
            Status("Tuning helper removed. GPU caps and fan presets now ask for administrator approval each time.", detail: detail);
        else Status(detail, warning: true);
    }

    int _statusSeq;

    void Status(string text, bool warning = false, string? detail = null)
    {
        _statusSeq++;
        if (!IsDisposed)
        {
            _status.ForeColor = warning ? Theme.Warn : Theme.Fg;
            _status.Text = text;
            _tips.SetToolTip(_status, Theme.Wrap(detail is null ? text : $"{text}\n{detail}", 90));
            _status.AccessibilityObject.RaiseLiveRegionChanged();
        }
        if (!_main.IsDisposed) _main.Status(text);
    }
}
