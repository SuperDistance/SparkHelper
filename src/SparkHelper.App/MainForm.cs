using System.Drawing.Drawing2D;
using System.Globalization;
using SparkHelper.Core.Config;
using SparkHelper.Core.Fan;
using SparkHelper.Core.Memory;
using SparkHelper.Core.NvApp;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sensors;

namespace SparkHelper.App;

/// <summary>
/// G-Helper-style single window: mode buttons on top, live sensors, then CPU, NVIDIA,
/// memory, fan and system sections. Closing hides to the tray.
/// </summary>
internal sealed class MainForm : Form
{
    static readonly Color Bg = Color.FromArgb(28, 28, 30), Card = Color.FromArgb(40, 40, 44), Fg = Color.FromArgb(235, 235, 235),
        Dim = Color.FromArgb(150, 150, 155), Accent = Color.FromArgb(118, 185, 0) /* NVIDIA green */, Warn = Color.FromArgb(230, 160, 60);

    AppConfig _cfg = AppConfig.Load();
    readonly SensorHub _hub = new();
    readonly System.Windows.Forms.Timer _timer = new();
    readonly NotifyIcon _tray = new();
    readonly IFanProvider _fan = FanProviders.Detect();
    readonly bool _startHidden;
    bool _exiting;
    StreamWriter? _csv;

    readonly Dictionary<string, Button> _modeButtons = new();
    Label _cpu = null!, _gpu = null!, _npu = null!, _bat = null!, _therm = null!, _mem = null!, _memDetail = null!, _status = null!, _cooling = null!;
    TrackBar _acMax = null!, _dcMax = null!, _epp = null!;
    Label _acLbl = null!, _dcLbl = null!, _eppLbl = null!;
    NumericUpDown _cpuFreq = null!, _gpuMax = null!;
    Label _modeDesc = null!, _helperLbl = null!;
    readonly ToolTip _tips = new();
    ComboBox _boost = null!;
    CheckBox _lid = null!, _batteryBoost = null!, _log = null!, _auto = null!, _startup = null!;
    Sparklines? _spark;
    DateTime _memRefreshed;
    OsdForm? _osd;
    const int HotkeyId = 0x5348;
    bool _loading;

    public MainForm(bool startHidden)
    {
        _startHidden = startHidden;
        // Layout is written in 96-DPI units and scaled explicitly below: designer-less forms don't get
        // WinForms' automatic DPI scaling (fonts scaled, bounds didn't on the 175% OmniBook panel).
        AutoScaleMode = AutoScaleMode.None;
        Text = "SparkHelper";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        BackColor = Bg; ForeColor = Fg;
        Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(500, 780);

        BuildUi();
        float dpiScale = DeviceDpi / 96f;
        if (dpiScale > 1.01f) Scale(new SizeF(dpiScale, dpiScale));
        BuildTray();
        LoadControls();

        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _timer.Interval = Math.Max(500, _cfg.RefreshMs);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        _ = RefreshBatteryBoostAsync();
    }

    // ------------------------------------------------------------------ layout
    void BuildUi()
    {
        var root = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoScroll = true, Padding = new Padding(12, 10, 12, 10), BackColor = Bg,
        };
        Controls.Add(root);
        int w = ClientSize.Width - 40;

        // Modes
        var modes = Section(root, "Performance mode", w);
        var modeRow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Width = w - 16, BackColor = Card };
        foreach (var m in _cfg.Modes)
        {
            var b = new Button
            {
                Text = m.Name, Width = (w - 64) / Math.Min(3, _cfg.Modes.Count), Height = 44, FlatStyle = FlatStyle.Flat,
                BackColor = Bg, ForeColor = Fg, Margin = new Padding(3), Tag = m.Name, Cursor = Cursors.Hand,
            };
            b.FlatAppearance.BorderColor = Dim;
            b.Click += async (_, _) => await ApplyModeAsync(m);
            if (m.Description is { } d) _tips.SetToolTip(b, d);
            _modeButtons[m.Name] = b;
            modeRow.Controls.Add(b);
        }
        modes.Controls.Add(modeRow);
        _modeDesc = Note("", w);
        modes.Controls.Add(_modeDesc);
        _auto = Check(modes, "", w);
        _auto.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _cfg.AutoSwitch = _auto.Checked; _cfg.Save();
            Status($"Auto-switch {(_auto.Checked ? "on" : "off")}");
            LoadControls();
        };

        // Sensors
        var sensors = Section(root, "Sensors", w);
        _cpu = Value(sensors, w); _gpu = Value(sensors, w); _npu = Value(sensors, w); _therm = Value(sensors, w); _bat = Value(sensors, w);
        _spark = new Sparklines { Width = w - 20, BackColor = Card, ForeColor = Fg, Margin = new Padding(0, 6, 0, 0) };
        sensors.Controls.Add(_spark);

        // CPU
        var cpu = Section(root, "CPU limits", w);
        (_acMax, _acLbl) = Slider(cpu, "Max processor state (plugged in)", w);
        (_dcMax, _dcLbl) = Slider(cpu, "Max processor state (battery)", w);
        _acMax.Minimum = 30; _dcMax.Minimum = 30;
        _acMax.ValueChanged += (_, _) => { _acLbl.Text = $"{_acMax.Value}%"; };
        _dcMax.ValueChanged += (_, _) => { _dcLbl.Text = $"{_dcMax.Value}%"; };
        _acMax.MouseUp += (_, _) => ApplyCpuMax(true, _acMax.Value);
        _dcMax.MouseUp += (_, _) => ApplyCpuMax(false, _dcMax.Value);
        _acMax.KeyUp += (_, _) => ApplyCpuMax(true, _acMax.Value);
        _dcMax.KeyUp += (_, _) => ApplyCpuMax(false, _dcMax.Value);
        var boostRow = Row(cpu, w);
        boostRow.Controls.Add(new Label { Text = "Boost policy", AutoSize = true, ForeColor = Fg, Margin = new Padding(0, 6, 12, 0) });
        _boost = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, BackColor = Bg, ForeColor = Fg, FlatStyle = FlatStyle.Flat };
        _boost.Items.AddRange(Enum.GetNames<BoostMode>());
        _boost.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _boost.SelectedItem is not string s) return;
            var bm = Enum.Parse<BoostMode>(s);
            Status(PowerControl.SetBoost(true, bm) == 0 && PowerControl.SetBoost(false, bm) == 0 ? $"Boost policy -> {bm}" : "Boost policy change failed");
        };
        boostRow.Controls.Add(_boost);

        // NVIDIA
        var nv = Section(root, "NVIDIA", w);
        _batteryBoost = Check(nv, "Battery Boost (via NVIDIA app)", w);
        _batteryBoost.CheckedChanged += async (_, _) => { if (!_loading) await SetBatteryBoostAsync(_batteryBoost.Checked); };

        // Memory
        var mem = Section(root, "Unified memory (RAM / VRAM split)", w);
        _mem = Value(mem, w);
        _memDetail = Note("", w); mem.Controls.Add(_memDetail);
        var memRow = Row(mem, w);
        memRow.Controls.Add(ButtonX("Change allocation in NVIDIA app…", (_, _) =>
        {
            if (UnifiedMemory.OpenNvidiaApp()) Status("Opened NVIDIA app: System > Advanced > GPU Memory Allocation (applies after restart)");
            else Status("NVIDIA app not found");
        }, 260));
        memRow.Controls.Add(ButtonX("Plan split…", (_, _) => { using var f = new MemoryPlannerForm(_cfg); f.ShowDialog(this); }, 130));

        // Fan
        var fan = Section(root, "Fan", w);
        _cooling = Value(fan, w);
        fan.Controls.Add(Note("Turbo sets the cooling policy to Active (fan ramps before the CPU is slowed) on AC and battery; Silent sets Passive. " +
                              "The curve itself is in the EC firmware.", w));

        // Tuning (vendor-neutral: Windows CPPC + NVML)
        var tune = Section(root, "Tuning", w);
        var caps = Core.Tuning.GpuTuning.Capabilities();
        var cpuRow = Row(tune, w);
        cpuRow.Controls.Add(new Label { Text = "CPU frequency cap (AC, MHz, 0 = none)", AutoSize = true, ForeColor = Fg, Margin = new Padding(0, 6, 8, 0) });
        _cpuFreq = new NumericUpDown { Minimum = 0, Maximum = 6000, Increment = 100, Width = 80, BackColor = Bg, ForeColor = Fg };
        cpuRow.Controls.Add(_cpuFreq);
        cpuRow.Controls.Add(ButtonX("Apply", (_, _) =>
            Status(PowerControl.SetCpuFreqMax(true, (uint)_cpuFreq.Value) == 0 ? $"CPU frequency cap (AC) -> {(_cpuFreq.Value == 0 ? "none" : $"{_cpuFreq.Value} MHz")}" : "CPU frequency cap failed"), 70));
        (_epp, _eppLbl) = Slider(tune, "Energy/performance preference (AC) — 0 = performance, 100 = efficiency", w);
        _epp.Minimum = 0; _epp.Maximum = 100;
        _epp.ValueChanged += (_, _) => _eppLbl.Text = _epp.Value.ToString();
        void ApplyEpp() { if (!_loading) Status(PowerControl.SetEpp(true, (uint)_epp.Value, false) == 0 && PowerControl.SetEpp(true, (uint)_epp.Value, true) == 0 ? $"EPP (AC) -> {_epp.Value}" : "EPP change failed"); }
        _epp.MouseUp += (_, _) => ApplyEpp(); _epp.KeyUp += (_, _) => ApplyEpp();

        var gpuRow = Row(tune, w);
        gpuRow.Controls.Add(new Label { Text = "GPU max clock (MHz)", AutoSize = true, ForeColor = Fg, Margin = new Padding(0, 6, 8, 0) });
        _gpuMax = new NumericUpDown { Minimum = Math.Max(208, caps.MinMHz), Maximum = Math.Max(3003, caps.MaxMHz), Increment = 100, Value = Math.Max(3003, caps.MaxMHz), Width = 80, BackColor = Bg, ForeColor = Fg, Enabled = caps.ClockLock };
        gpuRow.Controls.Add(_gpuMax);
        gpuRow.Controls.Add(ButtonX("Cap", async (_, _) => await SetProfileGpuCapAsync((uint)_gpuMax.Value), 60));
        gpuRow.Controls.Add(ButtonX("Uncap", async (_, _) => await SetProfileGpuCapAsync(0), 70));
        var helperRow = Row(tune, w);
        _helperLbl = new Label { AutoSize = true, ForeColor = Fg, Margin = new Padding(0, 6, 8, 0) };
        helperRow.Controls.Add(_helperLbl);
        helperRow.Controls.Add(ButtonX("Install helper", async (_, _) => await HelperAsync("install"), 110));
        helperRow.Controls.Add(ButtonX("Remove", async (_, _) => await HelperAsync("uninstall"), 70));
        tune.Controls.Add(Note(
            $"GPU cap is saved in the current profile and re-applied at logon/resume and on profile switch by the tuning helper " +
            $"(one-time UAC to install). Power limit {(caps.PowerLimit ? "available" : "not exposed")}, " +
            $"clock offset/undervolt {(caps.OffsetsUnlocked ? "available" : "locked by driver (range 0..0)")}, voltage {(caps.VoltageControl ? "available" : "not exposed")}. " +
            "Package TDP is firmware-owned. A lower cap = lower voltage = better performance per watt.", w));

        // System
        var sys = Section(root, "System", w);
        _lid = Check(sys, "Keep running when the lid is closed", w);
        _lid.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            var act = _lid.Checked ? LidAction.DoNothing : LidAction.Sleep;
            Status(PowerControl.SetLid(true, act) == 0 && PowerControl.SetLid(false, act) == 0 ? $"Lid action -> {act}" : "Lid change failed");
        };
        _startup = Check(sys, "Start with Windows (in the tray)", w);
        _startup.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            try { Startup.Set(_startup.Checked); Status($"Start with Windows {(_startup.Checked ? "on" : "off")}"); }
            catch (Exception ex) { Status($"Startup: {ex.Message}"); }
        };
        sys.Controls.Add(Note(string.IsNullOrEmpty(_cfg.CycleHotkey) ? "" : $"Hotkey {_cfg.CycleHotkey} cycles profiles (change CycleHotkey in config.json).", w));
        _log = Check(sys, "Log sensors to CSV", w);
        _log.CheckedChanged += (_, _) => { if (!_loading) ToggleCsv(_log.Checked); };
        var sysRow = Row(sys, w);
        sysRow.Controls.Add(ButtonX("Restore Windows defaults", (_, _) =>
        {
            var log = ModeManager.RestoreWindowsDefaults(_cfg);
            LoadControls();
            Status(string.Join(" | ", log));
        }, 200));
        sysRow.Controls.Add(ButtonX("Open config", (_, _) => { try { System.Diagnostics.Process.Start("explorer.exe", AppConfig.Folder); } catch { } }, 110));

        _status = new Label { AutoSize = false, Width = w, Height = 40, ForeColor = Dim, Margin = new Padding(0, 6, 0, 0) };
        root.Controls.Add(_status);
    }

    FlowLayoutPanel Section(Control parent, string title, int w)
    {
        parent.Controls.Add(new Label { Text = title.ToUpperInvariant(), AutoSize = true, ForeColor = Accent, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(2, 10, 0, 4) });
        var p = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Width = w, MinimumSize = new Size(w, 0), BackColor = Card, Padding = new Padding(8) };
        parent.Controls.Add(p);
        return p;
    }

    static FlowLayoutPanel Row(Control parent, int w)
    {
        var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Width = w - 16, Margin = new Padding(0, 4, 0, 0) };
        parent.Controls.Add(r);
        return r;
    }

    Label Value(Control parent, int w, string text = "…")
    {
        var l = new Label { Text = text, AutoSize = true, MaximumSize = new Size(w - 20, 0), ForeColor = Fg, Font = new Font("Cascadia Mono", 8.5f), Margin = new Padding(0, 2, 0, 2) };
        if (l.Font.Name != "Cascadia Mono") l.Font = new Font("Consolas", 9f);
        parent.Controls.Add(l);
        return l;
    }

    Label Note(string text, int w) => new() { Text = text, AutoSize = true, MaximumSize = new Size(w - 20, 0), ForeColor = Dim, Margin = new Padding(0, 4, 0, 2) };

    CheckBox Check(Control parent, string text, int w)
    {
        var c = new CheckBox { Text = text, AutoSize = true, ForeColor = Fg, Margin = new Padding(0, 4, 0, 4) };
        parent.Controls.Add(c);
        return c;
    }

    (TrackBar, Label) Slider(Control parent, string title, int w)
    {
        var head = Row(parent, w);
        head.Controls.Add(new Label { Text = title, AutoSize = true, ForeColor = Fg, Margin = new Padding(0, 4, 8, 0) });
        var val = new Label { AutoSize = true, ForeColor = Accent, Margin = new Padding(0, 4, 0, 0) };
        head.Controls.Add(val);
        var tb = new TrackBar { Minimum = 0, Maximum = 100, TickFrequency = 10, SmallChange = 5, LargeChange = 10, Width = w - 24, BackColor = Card };
        parent.Controls.Add(tb);
        return (tb, val);
    }

    Button ButtonX(string text, EventHandler click, int width)
    {
        var b = new Button { Text = text, Width = width, Height = 30, FlatStyle = FlatStyle.Flat, BackColor = Bg, ForeColor = Fg, Margin = new Padding(0, 0, 6, 0) };
        b.FlatAppearance.BorderColor = Dim;
        b.Click += click;
        return b;
    }

    // ------------------------------------------------------------------ tray
    void BuildTray()
    {
        var menu = new ContextMenuStrip();
        foreach (var m in _cfg.Modes) menu.Items.Add(m.Name, null, async (_, _) => await ApplyModeAsync(m));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open SparkHelper", null, (_, _) => ShowWindow());
        menu.Items.Add("Exit", null, (_, _) => { _exiting = true; Close(); });
        _tray.ContextMenuStrip = menu;
        _tray.Text = "SparkHelper";
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleWindow(); };
        _tray.Visible = true;
        UpdateTrayIcon();
    }

    void UpdateTrayIcon()
    {
        var letter = string.IsNullOrEmpty(_cfg.CurrentMode) ? "S" : _cfg.CurrentMode[..1].ToUpperInvariant();
        var color = _cfg.CurrentMode.ToLowerInvariant() switch
        {
            "battery saver" => Color.FromArgb(80, 160, 255),
            "performance" => Color.FromArgb(255, 90, 60),
            "windows" => Dim,
            _ => Accent,
        };
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var br = new SolidBrush(color);
            g.FillEllipse(br, 1, 1, 30, 30);
            using var f = new Font("Segoe UI", 15, FontStyle.Bold, GraphicsUnit.Pixel);
            var sz = g.MeasureString(letter, f);
            g.DrawString(letter, f, Brushes.Black, (32 - sz.Width) / 2, (32 - sz.Height) / 2);
        }
        var old = _tray.Icon;
        _tray.Icon = Icon.FromHandle(bmp.GetHicon());
        Icon = _tray.Icon;
        old?.Dispose();
    }

    void ToggleWindow() { if (Visible) Hide(); else ShowWindow(); }

    void ShowWindow()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        Location = new Point(area.Right - Width - 12, Math.Max(area.Top, area.Bottom - Height - 12));
        Show(); Activate();
    }

    protected override void SetVisibleCore(bool value)
    {
        if (!IsHandleCreated && _startHidden) { CreateHandle(); value = false; }
        base.SetVisibleCore(value);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ShowWindow();
        // Focus would otherwise land on the boost combo and scroll the panel to the middle.
        if (_modeButtons.Count > 0) ActiveControl = _modeButtons.Values.First();
        if (Controls.Count > 0 && Controls[0] is ScrollableControl sc) sc.AutoScrollPosition = new Point(0, 0);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        _timer.Stop();
        if (IsHandleCreated) UnregisterHotKey(Handle, HotkeyId);
        _osd?.Dispose();
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _csv?.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _hub.Dispose();
        base.OnFormClosing(e);
    }

    // ------------------------------------------------------------------ behaviour
    void LoadControls()
    {
        _loading = true;
        try
        {
            _acMax.Value = (int)Math.Clamp(PowerControl.GetCpuMax(true) ?? 100, 30, 100);
            _dcMax.Value = (int)Math.Clamp(PowerControl.GetCpuMax(false) ?? 100, 30, 100);
            _acLbl.Text = $"{_acMax.Value}%"; _dcLbl.Text = $"{_dcMax.Value}%";
            _boost.SelectedItem = (PowerControl.GetBoost(true) ?? BoostMode.Aggressive).ToString();
            _lid.Checked = PowerControl.GetLid(true) == LidAction.DoNothing && PowerControl.GetLid(false) == LidAction.DoNothing;
            _cooling.Text = $"Cooling policy  AC {PowerControl.GetCooling(true)} · battery {PowerControl.GetCooling(false)}";
            _cpuFreq.Value = Math.Min(_cpuFreq.Maximum, PowerControl.GetCpuFreqMax(true) ?? 0);
            _startup.Checked = Startup.IsEnabled;
            _auto.Checked = _cfg.AutoSwitch;
            _auto.Text = $"Auto-switch: plugged in → {_cfg.AcProfile}, battery → {_cfg.BatteryProfile}";
            var cur = _cfg.Find(_cfg.CurrentMode);
            _modeDesc.Text = cur?.Description ?? (_cfg.CurrentMode == "Windows" ? "Windows defaults (restored)" : "");
            if (cur?.GpuMaxClockMHz is uint gc && gc > 0) _gpuMax.Value = Math.Clamp(gc, _gpuMax.Minimum, _gpuMax.Maximum);
            else _gpuMax.Value = _gpuMax.Maximum;
            UpdateHelperLabel();
            _epp.Value = (int)Math.Min(100, PowerControl.GetEpp(true, true) ?? 30);
            _eppLbl.Text = _epp.Value.ToString();
            _log.Checked = _csv != null;
            foreach (var (name, b) in _modeButtons)
            {
                bool on = name.Equals(_cfg.CurrentMode, StringComparison.OrdinalIgnoreCase);
                b.FlatAppearance.BorderColor = on ? Accent : Dim;
                b.FlatAppearance.BorderSize = on ? 2 : 1;
            }
        }
        finally { _loading = false; }
    }

    async Task ApplyModeAsync(ModeProfile m)
    {
        var log = await ModeManager.ApplyAsync(_cfg, m);
        LoadControls();
        UpdateTrayIcon();
        var problems = log.Where(l => l.Contains("failed") || l.Contains("skipped")).ToList();
        Status($"{m.Name}: {(problems.Count == 0 ? "applied" : string.Join(" | ", problems))}");
        ShowOsd(m.Name, m.Description ?? "");
    }

    void ShowOsd(string title, string subtitle)
    {
        if (!_cfg.ShowOsd) return;
        _osd ??= new OsdForm();
        _osd.ShowMessage(title, subtitle, ModeColor(title));
    }

    static Color ModeColor(string mode) => mode.ToLowerInvariant() switch
    {
        "battery saver" => Color.FromArgb(80, 160, 255),
        "performance" => Color.FromArgb(255, 90, 60),
        "windows" => Dim,
        _ => Accent,
    };

    // ---- global hotkey: cycle profiles (like G-Helper's Fn+F5)
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (ParseHotkey(_cfg.CycleHotkey) is (uint mods, uint vk) && !RegisterHotKey(Handle, HotkeyId, mods | 0x4000 /* MOD_NOREPEAT */, vk))
            BeginInvoke(() => Status($"Hotkey {_cfg.CycleHotkey} is in use by another app"));
    }

    static (uint, uint)? ParseHotkey(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        uint mods = 0; Keys key = Keys.None;
        foreach (var part in spec.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= 0x2; break;
                case "alt": mods |= 0x1; break;
                case "shift": mods |= 0x4; break;
                case "win": mods |= 0x8; break;
                default: if (!Enum.TryParse(part, true, out key)) return null; break;
            }
        }
        return key == Keys.None ? null : (mods, (uint)key);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 /* WM_HOTKEY */ && (int)m.WParam == HotkeyId)
        {
            int i = _cfg.Modes.FindIndex(x => x.Name.Equals(_cfg.CurrentMode, StringComparison.OrdinalIgnoreCase));
            var next = _cfg.Modes[(i + 1) % _cfg.Modes.Count];
            _ = ApplyModeAsync(next);
        }
        base.WndProc(ref m);
    }

    void ApplyCpuMax(bool ac, int value)
    {
        uint st = PowerControl.SetCpuMax(ac, (uint)value);
        Status(st == 0 ? $"CPU max ({(ac ? "AC" : "battery")}) -> {value}%" : $"CPU max change failed (0x{st:X})");
    }

    /// <summary>
    /// AC/battery change. With the helper installed its event-triggered task switches the profile (elevated, incl.
    /// GPU cap) and we only reload; without it we switch in-process (no GPU cap).
    /// </summary>
    void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode != Microsoft.Win32.PowerModes.StatusChange) return;
        BeginInvoke(async () =>
        {
            if (Core.Service.TuningHelper.IsInstalled) await Task.Delay(5000);
            else if (_cfg.AutoSwitch && _cfg.Find(_cfg.ProfileFor(ModeManager.OnAc())) is { } target && target.Name != _cfg.CurrentMode)
                await ModeManager.ApplyAsync(_cfg, target, remember: false);
            string before = _cfg.CurrentMode;
            _cfg = AppConfig.Load();
            LoadControls();
            UpdateTrayIcon();
            Status($"Power source: {(ModeManager.OnAc() ? "AC" : "battery")} → {_cfg.CurrentMode}");
            if (_cfg.CurrentMode != before)
                ShowOsd(_cfg.CurrentMode, ModeManager.OnAc() ? "Plugged in" : "On battery");
        });
    }

    /// <summary>Stores the cap in the current profile, then applies it via the helper (or one UAC prompt without it).</summary>
    async Task SetProfileGpuCapAsync(uint cap)
    {
        if (_cfg.Find(_cfg.CurrentMode) is { } m) { m.GpuMaxClockMHz = cap; _cfg.Save(); }
        string what = cap == 0 ? "GPU uncapped" : $"GPU cap {cap} MHz";
        if (await Task.Run(Core.Service.TuningHelper.TriggerApply)) { Status($"{what} saved to {_cfg.CurrentMode}, applied by helper"); return; }
        Status("Waiting for UAC approval… (install the helper to skip this)");
        var exe = Environment.ProcessPath!;
        var args = cap == 0 ? new[] { "--gpu-reset" } : new[] { "--gpu-lock", Core.Tuning.GpuTuning.Capabilities().MinMHz.ToString(), cap.ToString() };
        Status(await Task.Run(() => Core.Elevation.RunElevated(exe, args)));
    }

    async Task HelperAsync(string verb)
    {
        string spark = Path.Combine(AppContext.BaseDirectory, "spark.exe");
        if (!File.Exists(spark)) { Status("spark.exe not found next to SparkHelper.exe (use the published build)"); return; }
        Status("Waiting for UAC approval…");
        Status((await Task.Run(() => Core.Elevation.RunElevated(spark, new[] { "service", verb }))).Replace(Environment.NewLine, " | "));
        UpdateHelperLabel();
    }

    void UpdateHelperLabel() => _helperLbl.Text = Core.Service.TuningHelper.IsInstalled ? "Tuning helper: installed" : "Tuning helper: not installed";

    async Task RefreshBatteryBoostAsync()
    {
        try
        {
            using var nv = new NvAppClient();
            if (!await nv.ConnectAsync()) { _batteryBoost.Enabled = false; _batteryBoost.Text += " — NVIDIA app not running"; return; }
            var st = await nv.GetBatteryBoostAsync();
            _loading = true;
            _batteryBoost.Enabled = st?.Supported == true;
            _batteryBoost.Checked = st?.Enabled == true;
        }
        catch { _batteryBoost.Enabled = false; }
        finally { _loading = false; }
    }

    async Task SetBatteryBoostAsync(bool on)
    {
        try
        {
            using var nv = new NvAppClient();
            Status(await nv.ConnectAsync() ? $"Battery Boost: {await nv.SetBatteryBoostAsync(on)}" : "NVIDIA app not reachable");
        }
        catch (Exception e) { Status($"Battery Boost: {e.Message}"); }
        await RefreshBatteryBoostAsync();
    }

    void ToggleCsv(bool on)
    {
        _csv?.Dispose(); _csv = null;
        if (!on) { Status("CSV logging off"); return; }
        Directory.CreateDirectory(AppConfig.LogFolder);
        var path = Path.Combine(AppConfig.LogFolder, $"sensors-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        _csv = new StreamWriter(path);
        _csv.WriteLine("time,cpu_util,p_util,e_util,cpu_mhz,gpu_w,gpu_c,gpu_mhz,gpu_util,npu_w,system_draw_w,thermal_max_c,mode");
        Status($"Logging to {path}");
    }

    static string F(double? v, string fmt = "0") => v is double d ? d.ToString(fmt, CultureInfo.InvariantCulture) : "-";

    void Tick()
    {
        SensorSnapshot s;
        try { s = _hub.Sample(); } catch (Exception e) { Status(e.Message); return; }
        var c = s.Cpu; var g = s.Gpu; var n = s.Npu; var b = s.Battery;
        _spark?.Add(g?.PowerW, s.MaxThermalC, c.UtilPct, b?.SystemDrawW);
        var tip = $"SparkHelper · {_cfg.CurrentMode}\nGPU {F(g?.PowerW, "0.0")} W {g?.TempC}°C · SoC {F(s.MaxThermalC)}°C" + (b?.SystemDrawW is double w ? $"\nSystem {w:0.0} W" : "");
        _tray.Text = tip.Length > 127 ? tip[..127] : tip;
        WriteCsv(s);
        if (!Visible) return;   // hidden: no label/layout work (the expensive part of a tick)

        _cpu.Text = $"CPU  {F(c.UtilPct),3}%  (P {F(c.PCoreUtilPct)}% · E {F(c.ECoreUtilPct)}%)  {F(c.FreqMHz)} MHz";
        _gpu.Text = g is null ? "GPU  n/a" : $"GPU  {F(g.PowerW, "0.0")} W  {g.TempC}°C  {g.ClockMHz} MHz  {g.UtilPct}%  P{g.PState}  [{g.ReasonsText}]";
        _npu.Text = n is null ? "NPU  n/a" : $"NPU  {F(n.PowerW, "0.00")} W  {n.TempC}°C";
        _therm.Text = $"SoC  {F(s.MaxThermalC, "0.0")} °C   (" + string.Join(", ", s.ThermalZonesC.Select(z => $"{z.Key.Replace(@"\_TZ.", "")} {z.Value:0}")) + ")";
        _therm.ForeColor = s.MaxThermalC >= 90 ? Warn : Fg;
        _bat.Text = b is null ? "Battery n/a" :
            $"BAT  {b.Percent:0}%  {(b.AcOnline ? (b.Charging ? $"charging {b.RateW:0.0} W" : "on AC") : $"system draw {b.SystemDrawW:0.0} W")}";

        if (DateTime.Now - _memRefreshed > TimeSpan.FromSeconds(15) || _mem.Text == "…")
        {
            _memRefreshed = DateTime.Now;
            var m = UnifiedMemory.Read(g);
            _mem.Text = $"GPU {F(m.CarveoutGB, "0.0")} GB dedicated  |  OS RAM {m.OsVisibleGB:0.0} GB";
            var view = AllocationStore.Get(_cfg, m);
            var fw = view.Info;
            string fwText = $"Firmware: {fw.MinMiB / 1024.0:0.#}–{fw.MaxMiB / 1024.0:0.#} GB in {fw.StepMiB} MiB steps" +
                            (fw.RestartPending ? $" · RESTART PENDING → {fw.CurrentMiB / 1024.0:0.#} GB" : "") +
                            (view.Source == AllocationSource.Estimated ? " (estimated)" : "");
            _memDetail.Text = $"GPU used {F(m.CarveoutUsedGB, "0.0")} GB · GPU may also borrow {F(m.SharedGpuGB, "0.0")} GB of OS RAM · CPU-only {F(m.CpuOnlyGB, "0.0")} GB · RAM free {m.OsAvailableGB:0.0} GB · installed {m.InstalledGB:0} GB\n{fwText}";
            _memDetail.ForeColor = fw.RestartPending ? Warn : Dim;
        }
    }

    void WriteCsv(SensorSnapshot s)
    {
        if (_csv is null) return;
        var c = s.Cpu; var g = s.Gpu; var n = s.Npu; var b = s.Battery;
        _csv.WriteLine(string.Join(",", s.Time.ToString("o"), F(c.UtilPct, "0.0"), F(c.PCoreUtilPct, "0.0"), F(c.ECoreUtilPct, "0.0"), F(c.FreqMHz),
            F(g?.PowerW, "0.000"), g?.TempC, g?.ClockMHz, g?.UtilPct, F(n?.PowerW, "0.000"), F(b?.SystemDrawW, "0.000"), F(s.MaxThermalC, "0.0"), _cfg.CurrentMode));
        _csv.Flush();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        // Poll at 1 s while the window is open, 3 s in the tray (tooltip, graph history, CSV only).
        _timer.Interval = Visible ? Math.Max(500, _cfg.RefreshMs) : Math.Max(3000, _cfg.RefreshMs * 3);
        if (Visible) { _memRefreshed = DateTime.MinValue; Tick(); }
    }

    void Status(string text) => _status.Text = $"{DateTime.Now:HH:mm:ss}  {text}";
}
