using System.Globalization;
using System.Runtime.InteropServices;
using SparkHelper.Core.Config;
using SparkHelper.Core.Diagnostics;
using SparkHelper.Core.Memory;
using SparkHelper.Core.NvApp;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sensors;

namespace SparkHelper.App;

/// <summary>
/// Compact main window: profiles, auto-switch, four live tiles + graphs, memory, quick toggles.
/// Everything else lives in <see cref="AdvancedForm"/>. Closing hides to the tray.
/// </summary>
internal sealed partial class MainForm : Form
{
    internal AppConfig Cfg = AppConfig.Load();
    readonly SensorHub _hub = new(cpuPower: false);   // CPU watts only while something shows or logs them
    readonly System.Windows.Forms.Timer _timer = new();
    readonly System.Windows.Forms.Timer _positionTimer = new() { Interval = 500 };
    readonly NotifyIcon _tray = new();
    readonly Panel _dashboardPanel = new() { Dock = DockStyle.Fill, AutoScroll = true, TabStop = false };
    readonly SemaphoreSlim _profileActions = new(1);
    bool _suppressInitialShow, _placingDashboard;
    DashboardPosition? _pendingPosition;
    bool _exiting, _allowClose;
    internal StreamWriter? Csv;
    Branding.IconHandle? _trayIcon, _windowIcon;
    OsdForm? _osd;
    HoverBall? _ball;
    AdvancedForm? _advanced;
    SustainedForm? _sustainedForm;
    SustainedHost? _sustained;
    Caption _memCaption = null!;
    FlatButton _plan = null!;
    DateTime _memRefreshed, _lastStallCheck = DateTime.Now, _lastStallSeen = DateTime.Now;
    SensorSnapshot? _last;
    const int HotkeyId = 0x5348;
    const int DashboardWidth = 452, DashboardHeight = 692;
    const string ProfilePrompt = "Select a profile to apply its settings.";

    readonly Dictionary<string, ProfileCard> _cards = new();
    Label _title = null!, _subtitle = null!, _status = null!;
    Label _profileResult = null!;
    FlatButton _profileDetails = null!;
    string? _resultProfile;
    IReadOnlyList<ProfileApplyStep> _profileSteps = [];
    PillToggle _pin = null!, _auto = null!, _boost = null!, _lid = null!, _ballToggle = null!;
    StatTile _cpu = null!, _gpu = null!, _soc = null!, _power = null!, _mem = null!;
    Sparklines _spark = null!;
    NavRow _sustainedRow = null!;
    string? _sustainedTip;
    bool _loading;

    public MainForm(bool startHidden, bool afterUpdate = false)
    {
        _suppressInitialShow = startHidden;
        SuspendLayout();
        Text = WindowTitle;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        BackColor = Theme.Bg; ForeColor = Theme.Fg;
        Font = new Font("Segoe UI", 9f);
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(DashboardWidth, DashboardHeight);
        Location = Cfg.DashboardLocation is { } saved ? new Point(saved.X, saved.Y)
            : Screen.PrimaryScreen?.WorkingArea.Location ?? Point.Empty;
        _ = Handle;   // Resolve the starting monitor's DPI and receive events even when the dashboard starts hidden.

        Controls.Add(_dashboardPanel);
        BuildUi();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        ResumeLayout();
        PlaceDashboard();
        _positionTimer.Tick += (_, _) => SaveDashboardPosition();
        LoadControls();
        BuildTray();
        SyncHoverBall();
        _ballToggle.SetQuiet(_ball is not null);   // the controls were loaded before the ball existed: the switch read "off"
        StartSustained();
        StartUpdates(afterUpdate);
        // A previous run that crashed (or a reset) while the sleep guard was engaged: put the power button / lid back.
        try { if (SleepGuard.RestoreSaved()) Status("Restored the power button and lid actions left by an interrupted run."); } catch { }
        try { if (GpuFirst.RestoreSaved()) Status("Restored the CPU energy preference left by an interrupted run."); } catch { }

        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _timer.Interval = Math.Max(500, Cfg.RefreshMs);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        _ = RefreshBatteryBoostAsync();

        // Once the message loop runs (also when started hidden in the tray): re-apply the profile after a cleanup exit.
        var resume = new System.Windows.Forms.Timer { Interval = 1500 };
        resume.Tick += async (_, _) => { resume.Stop(); resume.Dispose(); await ResumeAfterExitAsync(); await CheckHelperBuildAsync(); };
        resume.Start();
        ListenForSecondInstance();
    }

    internal const string WindowTitle = "SparkHelper";
    internal const string ShowEvent = @"Local\SparkHelper.Show", ExitEvent = @"Local\SparkHelper.Exit",
        SettingsEvent = @"Local\SparkHelper.OpenSettings", SustainedEvent = @"Local\SparkHelper.OpenSustained",
        MemoryEvent = @"Local\SparkHelper.OpenMemory", UpdateEvent = @"Local\SparkHelper.OpenUpdate";
    readonly List<(EventWaitHandle Event, RegisteredWaitHandle Wait)> _signals = new();

    /// <summary>A second launch shows this window; <c>SparkHelper.exe --exit</c> quits cleanly (closes the FrameView session).</summary>
    void ListenForSecondInstance()
    {
        foreach (var (name, action) in new (string, Action)[]
        {
            (ShowEvent, ShowWindow), (ExitEvent, ExitWithCleanup), (AppConfig.SettingsChangedEvent, ReloadSettings),
            (SettingsEvent, () => { ShowWindow(); OpenAdvanced(); }), (SustainedEvent, OpenSustained),
            (MemoryEvent, () => { ShowWindow(); OpenMemoryPlanner(); }),
            (UpdateEvent, OpenUpdate),
        })
        {
            var ev = new EventWaitHandle(false, EventResetMode.AutoReset, name);
            var wait = ThreadPool.RegisterWaitForSingleObject(ev, (_, _) =>
            {
                try { BeginInvoke(action); }
                catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
            }, null, Timeout.Infinite, executeOnlyOnce: false);
            _signals.Add((ev, wait));
        }
    }

    void ReloadSettings()
    {
        if (_exiting) return;
        Cfg = AppConfig.Load();
        ClearProfileResult();
        SyncHoverBall();
        LoadControls();
        RefreshTrayProfiles();
        UpdateTrayIcon();
        if (_advanced is { IsDisposed: false }) _advanced.Reload();
    }

    // ------------------------------------------------------------------ layout (96-dpi units)
    T Add<T>(T c, int x, int y, int w, int h) where T : Control { c.SetBounds(x, y, w, h); _dashboardPanel.Controls.Add(c); return c; }

    void BuildUi()
    {
        const int P = 14, W = DashboardWidth - 2 * P;
        var logo = Add(new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Theme.Bg }, P, 12, 30, 30);
        logo.Image = Branding.RenderAppIcon((int)(30 * DeviceDpi / 96f) + 2);
        _title = Add(new Label { Text = "SparkHelper", Font = new Font("Segoe UI Semibold", 13f), ForeColor = Theme.Fg, BackColor = Theme.Bg, AutoSize = false }, 52, 9, 116, 24);
        _subtitle = Add(new Label { Font = new Font("Segoe UI", 8f), ForeColor = Theme.Dim, BackColor = Theme.Bg, AutoSize = false }, 53, 36, 380, 16);
        _pin = Add(new PillToggle { Text = "Always on top" }, P + W - 136, 9, 136, 26);
        _pin.CheckedChanged += (_, _) => SetAlwaysOnTop(_pin.Checked);
        Tip(_pin, "Keeps this window above other windows, so you can watch the readings next to a workload.");
        // Shown only when GitHub lists a newer release; the tray menu has the same entry.
        _updateButton = Add(new FlatButton { Text = "Update", Primary = true, Visible = false }, 170, 9, 90, 26);
        _updateButton.Click += (_, _) => OpenUpdate();
        Tip(_updateButton, "A newer release is on GitHub. Opens the update window with the version numbers and release notes; nothing is installed until you confirm there.");
        var github = Add(new FlatButton { Text = "SparkHelper on GitHub", Glyph = Branding.GitHubMark }, P + W - 136 - 8 - 26, 9, 26, 26);
        github.Click += (_, _) => OpenUrl(Core.Update.UpdateClient.ProjectUrl);
        Tip(github, "Opens SparkHelper's page on GitHub in your browser: source, releases and issues.");

        Add(new Caption("Profile"), P, 58, 200, 16);
        int cw = (W - 16) / 3;
        for (int i = 0; i < Math.Min(3, Cfg.Modes.Count); i++)
        {
            var m = Cfg.Modes[i];
            var card = Add(new ProfileCard { Title = m.Name, Subtitle = m.Description ?? "", Accent = Branding.ProfileColor(m.Name) }, P + i * (cw + 8), 76, cw, 70);
            card.Click += async (_, _) => await ApplyModeAsync(m);
            _cards[m.Name] = card;
        }
        _profileResult = Add(new Label
        {
            Text = ProfilePrompt,
            ForeColor = Theme.Dim, BackColor = Theme.Bg, TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true, UseMnemonic = false, LiveSetting = System.Windows.Forms.Automation.AutomationLiveSetting.Polite,
        }, P, 150, W - 94, 24);
        _profileDetails = Add(new FlatButton { Text = "Details…", AccessibleName = "Profile apply details", Visible = false }, P + W - 86, 150, 86, 24);
        _profileDetails.Click += (_, _) => ShowProfileDetails();

        _auto = Add(new PillToggle(), P, 182, W, 30);
        _auto.CheckedChanged += (_, _) => { if (_loading) return; bool on = _auto.Checked; Cfg = AppConfig.Update(c => c.AutoSwitch = on); Status($"Auto-switch {(on ? "on" : "off")}"); LoadControls(); };
        Tip(_auto, "Switches profile when the charger is plugged in or unplugged. Going to battery waits about 45 seconds, so a brief unplug does not slow a running job. " +
                   "Selecting a profile assigns it to the power source you are on.");

        Add(new Caption("Live"), P, 224, 200, 16);
        int tw = (W - 8) / 2;
        _cpu = Add(new StatTile { Caption = "CPU" }, P, 242, tw, 64);
        _tips.SetToolTip(_cpu, "CPU power (P and E cores) comes from a Windows energy meter or NVIDIA FrameView, read only while this window, the hover ball or CSV logging shows it.");
        _gpu = Add(new StatTile { Caption = "GPU" }, P + tw + 8, 242, tw, 64);
        Tip(_gpu, "GPU power, clock, load and temperature from the NVIDIA driver. The last value is the driver's power state: P0 is the fastest, higher numbers are slower states (P8 when idle).");
        _soc = Add(new StatTile { Caption = "SoC temperature" }, P, 314, tw, 64);
        Tip(_soc, "Windows thermal zones. The large number is the hottest one; the line below lists each zone in °C.");
        _power = Add(new StatTile { Caption = "Battery" }, P + tw + 8, 314, tw, 64);
        _spark = Add(new Sparklines { BackColor = Theme.Bg, ForeColor = Theme.Fg, TabStop = false,
            AccessibleName = "Graphs of the last 2 minutes", AccessibleRole = AccessibleRole.Graphic }, P, 386, W, 52);
        Tip(_spark, "The last 2 minutes. On battery the fourth graph is the whole laptop's draw from the battery gauge. On AC there is no such meter, so it shows the metered parts: CPU cores, GPU and NPU.");

        // What the sustained-performance controller is doing, one click from its window (it used to be reachable only
        // from the tray menu and from Tuning & settings).
        _sustainedRow = Add(new NavRow { Text = "Sustained performance" }, P, 446, W, 30);
        _sustainedRow.Click += (_, _) => OpenSustained();

        _memCaption = Add(new Caption("Unified memory"), P, 486, 200, 16);
        _mem = Add(new StatTile { Caption = "GPU dedicated" }, P, 504, W - 96, 64);
        _plan = Add(new FlatButton { Text = "Plan split…" }, P + W - 88, 504, 88, 64);
        _plan.Click += (_, _) => OpenMemoryPlanner();
        Tip(_plan, "Works out how much memory to give the GPU for a workload (for example a 70B language model) and how much that leaves Windows. The split itself is changed in the NVIDIA app.");

        Add(new Caption("Quick"), P, 578, 200, 16);
        int pw = (W - 16) / 3;
        _boost = Add(new PillToggle { Text = "Battery Boost" }, P, 596, pw, 30);
        _boost.CheckedChanged += async (_, _) => { if (!_loading) await SetBatteryBoostAsync(_boost.Checked); };
        _lid = Add(new PillToggle { Text = "Lid: keep on" }, P + pw + 8, 596, pw, 30);
        Tip(_lid, "While this is on, closing the lid does nothing, so a job keeps running with the lid closed. Turning it off puts your previous lid action back.");
        _lid.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            bool keep = _lid.Checked;
            Status(ApplyLid(keep));
            Cfg = AppConfig.Update(c => c.LidKeepOn = keep);
        };
        _ballToggle = Add(new PillToggle { Text = "Hover ball" }, P + 2 * (pw + 8), 596, pw, 30);
        _ballToggle.CheckedChanged += (_, _) => { if (!_loading) ShowBall(_ballToggle.Checked); };
        Tip(_ballToggle, "A small floating monitor that stays on top of other windows. Click it to open this window, drag it to move it, right-click it for profiles and readings.");

        var adv = Add(new FlatButton { Text = "Tuning & settings…", Primary = true }, P, 636, (W - 8) / 2, 32);
        adv.Click += (_, _) => OpenAdvanced();
        var restore = Add(new FlatButton { Text = "Restore Windows defaults" }, P + (W - 8) / 2 + 8, 636, (W - 8) / 2, 32);
        restore.Click += async (_, _) => await RestoreDefaultsAsync();
        Tip(restore, "Puts back the Windows power settings saved when SparkHelper first ran. With the tuning helper it also removes the GPU clock cap and returns the firmware thermal preset to its default. " +
                     "Profile switching then stays off until you select a profile again.");
        // Dim, not Faint: the status line carries results and errors and has to be readable (Faint is 3:1 on this background).
        _status = Add(new Label { ForeColor = Theme.Dim, BackColor = Theme.Bg, Font = new Font("Segoe UI", 7.75f), AutoSize = false, AutoEllipsis = true,
            UseMnemonic = false, AccessibleName = "Status" }, P, 672, W, 16);
    }

    void Tip(Control control, string text)
    {
        _tips.SetToolTip(control, Theme.Wrap(text));
        if (string.IsNullOrEmpty(control.AccessibleDescription)) control.AccessibleDescription = text;
    }

    /// <summary>Esc sends the dashboard back to the tray, like its × button.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Theme.IsEscape(keyData)) { Close(); return true; }
        // Ctrl+1, Ctrl+2, Ctrl+3 select the profile cards.
        int card = keyData switch { Keys.Control | Keys.D1 => 0, Keys.Control | Keys.D2 => 1, Keys.Control | Keys.D3 => 2, _ => -1 };
        if (card >= 0 && card < Math.Min(3, Cfg.Modes.Count)) { _ = ApplyModeAsync(Cfg.Modes[card]); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>What a profile sets, for its card's tooltip. Values a profile leaves alone are not listed.</summary>
    static string ProfileTip(ModeProfile m, int index)
    {
        static string Cap(uint? mhz) => mhz is null or 0 ? "none" : $"{mhz} MHz";
        static string Pair(string ac, string battery) => ac == battery ? ac : $"{ac} plugged in, {battery} on battery";
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(m.Description)) lines.Add(m.Description + Environment.NewLine);
        lines.Add($"Windows power mode: {m.Overlay}");
        if (m.EppAc is not null || m.EppDc is not null)
            lines.Add($"Energy preference (0 fastest, 100 most saving): {Pair(m.EppAc?.ToString() ?? "unchanged", m.EppDc?.ToString() ?? "unchanged")}");
        if (m.CpuMaxAc != 100 || m.CpuMaxDc != 100) lines.Add($"Max processor state: {Pair($"{m.CpuMaxAc}%", $"{m.CpuMaxDc}%")}");
        if (m.CpuFreqMaxAc is not null || m.CpuFreqMaxDc is not null) lines.Add($"CPU frequency cap: {Pair(Cap(m.CpuFreqMaxAc), Cap(m.CpuFreqMaxDc))}");
        if (m.GpuMaxClockMHz is not null) lines.Add($"GPU clock cap: {Cap(m.GpuMaxClockMHz)}");
        if (m.ThermalPreset is { } preset) lines.Add($"Firmware thermal preset: {preset.PresetId}");
        if (index < 3) lines.Add($"{Environment.NewLine}Click or press Ctrl+{index + 1} to apply.");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The Sustained performance row: the same headline its window shows, coloured by whether writes are on.</summary>
    void UpdateSustainedRow()
    {
        if (_sustained is not { } host) { _sustainedRow.SetState("Not available"); return; }
        var settings = host.Cfg.Sustained.ForProvider(host.Support.Provider?.Id);
        var (state, detail, _) = SustainedForm.Summary(settings, host.Compat, host.Controller);
        bool fault = host.Controller.State == Core.Sustained.ControllerState.Fault;
        _sustainedRow.SetState(state, fault || state.StartsWith("Paused", StringComparison.Ordinal) ? Theme.Warn
            : state.StartsWith("On", StringComparison.Ordinal) ? Theme.Accent : Theme.Dim);
        string limit = host.Controller.LastClassification is { } c ? $"GPU bottleneck: {SustainedForm.Label(c.Kind)}\n" : "";
        string tip = Theme.Wrap($"{limit}Automatic firmware writes: {state}\n{detail}\nClick to open Sustained performance.");
        // An open tooltip closes when it is set again, so it is set only when the text changes, ignoring numbers:
        // reasons carry countdowns and watts ("next write allowed in 41 s") that change every second.
        string key = System.Text.RegularExpressions.Regex.Replace(tip, @"\d+", "#");
        if (key == _sustainedTip) return;
        _sustainedTip = key;
        _tips.SetToolTip(_sustainedRow, tip);
    }

    bool _planning;

    void OpenMemoryPlanner()
    {
        if (_planning || !_plan.Enabled) return;   // it is a dialog: one at a time
        _planning = true;
        try { using var planner = new MemoryPlannerForm(Cfg); planner.ShowDialog(this); }
        finally { _planning = false; }
    }

    /// <summary>Brings a window of ours that is already open to the front, also when it was minimized.</summary>
    static void Restore(Form form)
    {
        if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
        form.Activate();
    }

    void OpenAdvanced()
    {
        Cfg = AppConfig.Load();
        if (_advanced is { IsDisposed: false }) { _advanced.Reload(); Restore(_advanced); return; }
        _advanced = new AdvancedForm(this);
        _advanced.Show(this);
    }

    internal void OpenSustained()
    {
        if (_sustained is null) { Status("Sustained performance: telemetry not started yet."); return; }
        if (_sustainedForm is { IsDisposed: false }) { SyncSustainedOwner(); Restore(_sustainedForm); return; }
        _sustainedForm = new SustainedForm(this, _sustained);
        SyncSustainedOwner();
        _sustainedForm.Show();
    }

    void SyncSustainedOwner()
    {
        if (_sustainedForm is { IsDisposed: false } sustained)
            sustained.Owner = TopMost && Visible && WindowState != FormWindowState.Minimized ? this : null;
    }

    void StartSustained()
    {
        try
        {
            _sustained = new SustainedHost();
            _sustained.EventRaised += e =>
            {
                if (e.Kind is not ("fault" or "warning")) return;
                if (e.Kind == "warning" && _sustained.Cfg.Sustained.Mode != Core.Sustained.SustainedMode.Experimental) return;
                BeginInvoke(() => _tray.ShowBalloonTip(10_000, e.Kind == "fault" ? "Sustained performance stopped" : "SoC temperature high", e.Message, ToolTipIcon.Warning));
            };
        }
        catch (Exception e) { Status($"Sustained performance unavailable: {e.Message}"); }
    }

    // ------------------------------------------------------------------ tray
    void BuildTray()
    {
        var menu = new ContextMenuStrip();
        // Left-click does the same as the first item, so it is the bold one.
        var open = new ToolStripMenuItem("Open SparkHelper", null, (_, _) => ShowWindow());
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(open);
        menu.Items.Add(new ToolStripSeparator());
        // The profile entries go here: RefreshTrayProfiles puts them in, and again after every settings change.
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Tuning && settings…", null, (_, _) => { ShowWindow(); OpenAdvanced(); });
        menu.Items.Add("Sustained performance…", null, (_, _) => OpenSustained());
        var ball = new ToolStripMenuItem("Hover ball", null, (_, _) => ShowBall(_ball is null));
        menu.Items.Add(ball);
        menu.Items.Add(new ToolStripSeparator());
        _trayUpdate = new ToolStripMenuItem("Check for updates…", null, (_, _) => OpenUpdate());
        menu.Items.Add(_trayUpdate);
        menu.Items.Add("Restore Windows defaults", null, async (_, _) => await RestoreDefaultsAsync());
        var exit = menu.Items.Add("Exit", null, (_, _) => ExitWithCleanup());
        exit.ToolTipText = "Closes SparkHelper and puts the Windows power settings back. Profiles return the next time it starts.";
        // The menu shows what is active: the current profile and whether the hover ball is on.
        menu.Opening += (_, _) =>
        {
            Interactive();
            foreach (var item in _trayProfiles)
                item.Checked = !Cfg.Suspended && string.Equals(item.Tag as string, Cfg.CurrentMode, StringComparison.OrdinalIgnoreCase);
            ball.Checked = _ball is not null;
        };
        _tray.ContextMenuStrip = menu;
        RefreshTrayProfiles();
        _tray.Text = "SparkHelper";
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        _tray.Visible = true;
        UpdateTrayIcon();
    }

    readonly List<ToolStripMenuItem> _trayProfiles = [];

    /// <summary>Profile entries below "Open SparkHelper" in the tray menu, rebuilt when settings change so added and deleted profiles show.</summary>
    void RefreshTrayProfiles()
    {
        if (_tray.ContextMenuStrip is not { } menu) return;
        foreach (var old in _trayProfiles)
        {
            menu.Items.Remove(old);
            old.Dispose();
        }
        _trayProfiles.Clear();
        int at = 2;   // after "Open SparkHelper" and its separator
        foreach (var m in Cfg.Modes)
        {
            var item = new ToolStripMenuItem(m.Name.Replace("&", "&&"), null, async (_, _) => await ApplyModeAsync(m)) { Tag = m.Name };
            _trayProfiles.Add(item);
            menu.Items.Insert(at++, item);
        }
    }

    internal void UpdateTrayIcon()
    {
        int px = Math.Max(16, (int)Math.Round(16 * DeviceDpi / 96f));
        using var bmp = Branding.RenderTrayGlyph(px, Branding.ProfileColor(ActiveProfile));
        var next = Branding.ToIcon(bmp);
        _tray.Icon = next.Icon;
        _trayIcon?.Dispose();
        _trayIcon = next;
        if (_windowIcon is null)
        {
            using var app = Branding.RenderAppIcon(Math.Max(32, (int)Math.Round(32 * DeviceDpi / 96f)));
            _windowIcon = Branding.ToIcon(app);
            Icon = _windowIcon.Icon;
        }
        _ball?.SetProfile(ActiveProfile);
    }

    /// <summary>The profile whose colour the tray icon and the hover ball carry: none while Windows defaults are restored.</summary>
    string? ActiveProfile => Cfg.Suspended ? null : Cfg.CurrentMode;

    /// <summary>
    /// Tray Exit (and <c>--exit</c>): undo SparkHelper's effects (Windows power settings, lid action, GPU cap and firmware fan
    /// mode via the helper) but remember the profile, which <see cref="ResumeAfterExitAsync"/> re-applies on the next start.
    /// Windows shutdown does not come through here.
    /// </summary>
    async void ExitWithCleanup()
    {
        if (_exiting) return;
        _exiting = true;
        await _profileActions.WaitAsync();
        try
        {
            if (IsDisposed) return;
            ModeManager.RestoreWindowsDefaults(AppConfig.Load(), forExit: true);
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine($"exit cleanup: {e.Message}"); }
        finally { _profileActions.Release(); }
        _allowClose = true;
        Close();
    }

    /// <summary>After an exit that restored Windows defaults, put the profile (and lid choice) back.</summary>
    async Task ResumeAfterExitAsync()
    {
        if (_exiting) return;
        Cfg = AppConfig.Load();
        // Suspended with no profile = the user chose "Restore Windows defaults": stay on Windows settings.
        if (!Cfg.Suspended || Cfg.Find(Cfg.CurrentMode) is null) return;
        string name = Cfg.AutoSwitch ? Cfg.ProfileFor(ModeManager.OnAc()) : Cfg.CurrentMode;
        if (Cfg.Find(name) is { } mode) await ApplyModeAsync(mode, remember: false, notify: false);
        else Cfg = AppConfig.Update(c => c.Suspended = false);
        if (_exiting) return;
        if (Cfg.LidKeepOn) ApplyLid(true);
        LoadControls();
    }

    /// <summary>
    /// The tuning helper is a copy of spark.exe made when it was installed. After an update of SparkHelper it stays the
    /// old build until "Install helper" is run again, and nothing said so.
    /// </summary>
    async Task CheckHelperBuildAsync()
    {
        try
        {
            if (await Task.Run(() => Core.Service.TuningHelper.UpdateAvailable()) && !_exiting && !IsDisposed)
                Status("Tuning helper is an older build: update it in Tuning & settings.",
                    Theme.Wrap("The tuning helper is a copy made when it was installed, so it is still the previous build. Open Tuning & settings and select Update helper (asks for administrator approval once)."));
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine($"helper check: {e.Message}"); }
    }

    /// <summary>
    /// The first time the window is closed, say that SparkHelper is still running and where: a new user otherwise
    /// cannot tell that × did not exit, or where the window went.
    /// </summary>
    void ShowTrayHintOnce()
    {
        if (Cfg.TrayHintShown || _exiting) return;
        try
        {
            Cfg = AppConfig.Update(c => c.TrayHintShown = true);
            _tray.ShowBalloonTip(8000, "SparkHelper is still running",
                "Profiles and auto-switch stay active. Click the tray icon to open the window again; right-click it for profiles and Exit.", ToolTipIcon.Info);
        }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine($"tray hint: {e.Message}"); }
    }

    string ApplyLid(bool keepOn)
    {
        var o = Cfg.Originals;
        LidAction ac = keepOn ? LidAction.DoNothing : OriginalSettings.LidWhenNotKeptOn(o?.LidAc),
                  dc = keepOn ? LidAction.DoNothing : OriginalSettings.LidWhenNotKeptOn(o?.LidDc);
        return PowerControl.SetLid(true, ac) == 0 && PowerControl.SetLid(false, dc) == 0 ? $"Lid action -> {ac}/{dc}" : "Lid change failed";
    }

    internal void ShowWindow()
    {
        if (_exiting) return;
        Interactive();
        _suppressInitialShow = false;
        _placingDashboard = true;
        try
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            FitDashboardToWorkingArea();
            KeepTitleBarVisible();
            if (!Visible) Show();
            ActivateDashboardOrDialog();
        }
        finally { _placingDashboard = false; }
    }

    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);

    void ActivateDashboardOrDialog()
    {
        if (!IsWindowEnabled(Handle))
        {
            const uint enabledPopup = 6;
            var dialog = GetLastActivePopup(Handle);
            if (dialog == Handle || !IsWindowEnabled(dialog) || !IsWindowVisible(dialog))
                dialog = GetWindow(Handle, enabledPopup);
            if (dialog != IntPtr.Zero && dialog != Handle && IsWindowVisible(dialog))
            {
                SetForegroundWindow(dialog);
                return;
            }
        }
        Activate();
    }

    void PlaceDashboard()
    {
        if (Cfg.DashboardLocation is { } saved) Location = new Point(saved.X, saved.Y);
        else if (Screen.PrimaryScreen is { } primary)
        {
            var area = primary.WorkingArea;
            FitDashboardToWorkingArea(area);
            Location = new Point(Math.Max(area.Left, area.Right - Width - 12), Math.Max(area.Top, area.Bottom - Height - 12));
        }
        FitDashboardToWorkingArea();
        KeepTitleBarVisible();
    }

    void FitDashboardToWorkingArea() => FitDashboardToWorkingArea(Screen.FromRectangle(Bounds).WorkingArea);

    void FitDashboardToWorkingArea(Rectangle area)
    {
        const int verticalScrollbarWidth = 2;
        int idealWidth = (int)Math.Round(DashboardWidth * DeviceDpi / 96.0);
        int idealHeight = (int)Math.Round(DashboardHeight * DeviceDpi / 96.0);
        int height = Math.Clamp(area.Height - (Height - ClientSize.Height), 1, idealHeight);
        int width = idealWidth + (height < idealHeight ? GetSystemMetricsForDpi(verticalScrollbarWidth, (uint)DeviceDpi) : 0);
        width = Math.Clamp(area.Width - (Width - ClientSize.Width), 1, width);
        var fit = new Size(width, height);
        if (ClientSize != fit) ClientSize = fit;
        if (height < idealHeight && Top + Height > area.Bottom) Top = area.Top;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        BeginInvoke(() =>
        {
            if (IsDisposed || WindowState != FormWindowState.Normal) return;
            FitDashboardToWorkingArea();
            KeepTitleBarVisible();
        });
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        if (WindowState != FormWindowState.Normal) return;
        FitDashboardToWorkingArea();
        KeepTitleBarVisible();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        SyncSustainedOwner();
    }

    void KeepTitleBarVisible()
    {
        var titleBar = new Rectangle(Left, Top, Width, SystemInformation.CaptionHeight);
        if (Screen.AllScreens.Any(screen =>
        {
            var visible = Rectangle.Intersect(titleBar, screen.WorkingArea);
            return visible.Width >= Math.Min(Width, 120 * DeviceDpi / 96) && visible.Height >= titleBar.Height;
        })) return;

        var area = Screen.FromRectangle(Bounds).WorkingArea;
        Location = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (_placingDashboard || !Visible || WindowState != FormWindowState.Normal) return;
        _pendingPosition = new(Left, Top);
        _positionTimer.Stop();
        _positionTimer.Start();
    }

    void SaveDashboardPosition()
    {
        _positionTimer.Stop();
        var position = _pendingPosition;
        _pendingPosition = null;
        if (position is null || position == Cfg.DashboardLocation) return;
        try { Cfg.DashboardLocation = AppConfig.Update(c => c.DashboardLocation = position).DashboardLocation; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status($"Could not save dashboard position. {e.Message}"); }
    }

    protected override void SetVisibleCore(bool value)
    {
        if (value && _suppressInitialShow) { _suppressInitialShow = false; value = false; }
        if (value && !_placingDashboard && WindowState == FormWindowState.Normal) FitDashboardToWorkingArea();
        base.SetVisibleCore(value);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var args = Environment.GetCommandLineArgs();
        if (args.Contains("--settings")) OpenAdvanced();
        if (args.Contains("--sustained")) OpenSustained();
        if (args.Contains("--memory")) BeginInvoke(OpenMemoryPlanner);
        if (args.Contains("--ball") && _ball is null) ShowBall(true);
        // After the window is up, so the dialog sits over the dashboard it describes.
        if (Cfg.ShowWelcome || args.Contains(WelcomeArg)) BeginInvoke(ShowWelcome);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveDashboardPosition();
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            ShowTrayHintOnce();
            return;
        }
        _exiting = true;
        _timer.Stop();
        _positionTimer.Dispose();
        _updateTimer.Dispose();
        foreach (var (ev, wait) in _signals) { wait.Unregister(null); ev.Dispose(); }
        _signals.Clear();
        if (IsHandleCreated) UnregisterHotKey(Handle, HotkeyId);
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _ball?.Close();
        _osd?.Dispose();
        Csv?.Dispose();
        _tray.Visible = false;
        _tray.Icon = null;
        _trayIcon?.Dispose();
        _tray.Dispose();
        _hub.Dispose();
        _displayGuard.Dispose();
        try { SleepGuard.RestoreSaved(); } catch { }
        try { GpuFirst.RestoreSaved(); } catch { }
        _sustained?.Dispose();
        base.OnFormClosing(e);
    }

    // ------------------------------------------------------------------ state
    internal void LoadControls()
    {
        _loading = true;
        try
        {
            foreach (var (name, card) in _cards)
            {
                card.Selected = !Cfg.Suspended && name.Equals(Cfg.CurrentMode, StringComparison.OrdinalIgnoreCase);
                // The card says what the profile is for; its tooltip says what it sets (kept current when profiles are edited).
                int index = Cfg.Modes.FindIndex(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                string tip = index >= 0 ? ProfileTip(Cfg.Modes[index], index) : "";
                if (_tips.GetToolTip(card) != tip) _tips.SetToolTip(card, tip);
            }
            if (_resultProfile is null) _profileResult.Text = IdleProfileLine;
            _pin.SetQuiet(Cfg.AlwaysOnTop);
            TopMost = Cfg.AlwaysOnTop;
            SyncSustainedOwner();
            _auto.SetQuiet(Cfg.AutoSwitch);
            // After "Restore Windows defaults" switching is paused although the toggle is on: say so on the toggle.
            _auto.Text = Cfg.AutoSwitch && Cfg.Suspended ? "Auto-switch  ·  paused until you select a profile"
                : $"Auto-switch  ·  AC → {Cfg.AcProfile}  ·  battery → {Cfg.BatteryProfile}";
            _auto.Invalidate();
            _lid.SetQuiet(PowerControl.GetLid(true) == LidAction.DoNothing && PowerControl.GetLid(false) == LidAction.DoNothing);
            _ballToggle.SetQuiet(_ball is not null);
            UpdateSubtitle();
        }
        finally { _loading = false; }
    }

    void SetAlwaysOnTop(bool enabled)
    {
        try
        {
            Cfg = AppConfig.Update(c => c.AlwaysOnTop = enabled);
            TopMost = enabled;
            SyncSustainedOwner();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _pin.SetQuiet(Cfg.AlwaysOnTop);
            Status($"Could not save Always on top. {e.Message}");
        }
    }

    void UpdateSubtitle()
    {
        var b = _last?.Battery ?? SensorHub.ReadBattery();
        string src = b is null ? "" : b.AcOnline ? $"plugged in · {b.Percent:0}%" : $"on battery · {b.Percent:0}%";
        _subtitle.Text = $"{Cfg.CurrentMode} profile   ·   {src}" + (PowerControl.EnergySaverOn ? "   ·   Energy Saver on" : "");
        _subtitle.ForeColor = PowerControl.EnergySaverOn ? Theme.Warn : Theme.Dim;
    }

    internal async Task ApplyModeAsync(ModeProfile m, bool remember = true, bool notify = true)
    {
        await _profileActions.WaitAsync();
        try
        {
            if (_exiting || IsDisposed) return;
            Cfg = AppConfig.Load();
            if (Cfg.Find(m.Name) is not { } latest) return;
            IReadOnlyList<ProfileApplyStep> steps;
            bool applyFailed = false;
            // Applying takes a second or two: say so at once, so a click is not repeated because nothing seemed to happen.
            _profileResult.ForeColor = Theme.Dim;
            _profileResult.Text = $"Applying {latest.Name}…";
            _profileDetails.Visible = false;
            try { steps = await ModeManager.ApplyWithResultsAsync(Cfg, latest, remember); }
            catch (Exception e)
            {
                applyFailed = true;
                steps = [new("profile", ProfileStepStatus.Failed, e.Message)];
            }
            if (_exiting || IsDisposed) return;
            Cfg = AppConfig.Load();
            // The profile wrote its own CPU energy preferences: while GPU first is engaged, those become the values it
            // restores, and the CPU goes back to 100 until the GPU is idle.
            if (!applyFailed && !Cfg.Suspended)
                try { _gpuFirst.Reassert(); } catch (Exception e) { Status($"GPU first: {e.Message}"); }
            LoadControls();
            UpdateTrayIcon();
            bool isActive = !Cfg.Suspended && string.Equals(Cfg.CurrentMode, latest.Name, StringComparison.OrdinalIgnoreCase);
            if (isActive || applyFailed) SetProfileResult(latest.Name, steps);
            else ClearProfileResult();
            if (notify && isActive)
                ShowOsd(latest.Name, steps.All(step => step.Status == ProfileStepStatus.Applied) ? latest.Description ?? "" : _profileResult.Text);
            if (_advanced is { IsDisposed: false }) _advanced.Reload();
        }
        finally { _profileActions.Release(); }
    }

    bool _restoreAsking;

    async Task RestoreDefaultsAsync()
    {
        if (_exiting || IsDisposed || _restoreAsking) return;
        // It undoes the active profile and pauses profile switching: say so first (it used to run on one click).
        string lid = AppConfig.Load().LidKeepOn ? "\n•  \"Lid: keep on\" is turned off and your previous lid action returns" : "";
        _restoreAsking = true;
        try
        {
            if (MessageBox.Show(Visible ? this : null,
                    "Restore the Windows power settings saved when SparkHelper first ran?\n\n" +
                    "•  Power mode, processor limits, boost and cooling policy go back to those values\n" +
                    "•  The GPU clock cap is removed and the firmware thermal preset returns to its default (through the tuning helper)" + lid + "\n" +
                    "•  Profile switching stays off until you select a profile again",
                    "Restore Windows defaults", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        }
        finally { _restoreAsking = false; }
        await _profileActions.WaitAsync();
        try
        {
            if (_exiting || IsDisposed) return;
            try
            {
                var steps = await Task.Run(() => ModeManager.RestoreWindowsDefaults(AppConfig.Load()));
                var problems = steps.Where(step => step.Contains("failed", StringComparison.OrdinalIgnoreCase) || step.Contains("skipped", StringComparison.OrdinalIgnoreCase)
                    || step.Contains("could not", StringComparison.OrdinalIgnoreCase)).ToList();
                // One line cannot hold ten steps: the summary goes on the line, every step in its tooltip.
                Status(problems.Count == 0 ? "Windows defaults restored. Select a profile to turn profile switching back on."
                    : $"Windows defaults restored with {problems.Count} problem{(problems.Count == 1 ? "" : "s")}: {problems[0]}",
                    string.Join(Environment.NewLine, steps.Select(step => Theme.Wrap(step, 90))));
            }
            catch (Exception e) { Status($"Restore Windows defaults failed. {e.Message}"); }
            if (_exiting || IsDisposed) return;
            Cfg = AppConfig.Load();
            ClearProfileResult();
            LoadControls();
            UpdateTrayIcon();
        }
        finally { _profileActions.Release(); }
    }

    internal void SetProfileResult(string profile, IReadOnlyList<ProfileApplyStep> steps)
    {
        _resultProfile = profile;
        _profileSteps = steps;
        bool incomplete = steps.Any(step => step.Status is ProfileStepStatus.Failed or ProfileStepStatus.Skipped);
        _profileResult.ForeColor = incomplete ? Theme.Warn : Theme.Dim;
        _profileResult.Text = ProfileSummary(steps);
        _profileDetails.Visible = true;
        _tips.SetToolTip(_profileResult, _profileResult.Text);
    }

    internal static string ProfileSummary(IReadOnlyList<ProfileApplyStep> steps)
    {
        var pending = steps.Where(step => step.Status != ProfileStepStatus.Applied).ToArray();
        if (pending.Length == 0) return "Profile applied";

        if (pending.Length < steps.Count && pending.All(step => step.Status == ProfileStepStatus.Skipped &&
            step.Setting is "gpuMaxClockMHz" or "fanMode" && step.Message.Contains("install the tuning helper", StringComparison.OrdinalIgnoreCase)))
        {
            string setting = pending.Length == 1 ? pending[0].Setting == "gpuMaxClockMHz" ? "GPU cap needs helper" : "Fan mode needs helper"
                : "GPU cap and fan mode need helper";
            return $"Windows settings applied · {setting}";
        }

        var counts = pending.GroupBy(step => step.Status).OrderByDescending(group => group.Key)
            .Select(group => $"{group.Count()} {group.Key.ToString().ToLowerInvariant()}");
        string outcome = pending.All(step => step.Status == ProfileStepStatus.Queued) ? "Waiting for tuning helper"
            : pending.Length < steps.Count ? "Profile partially applied" : "Profile apply incomplete";
        return $"{outcome} · {string.Join(", ", counts)}";
    }

    void ShowProfileDetails()
    {
        if (_resultProfile is null) return;
        var details = new TaskDialogPage
        {
            Caption = "Profile apply details",
            Heading = $"{_resultProfile} · {_profileResult.Text}",
            Text = string.Join(Environment.NewLine, _profileSteps.Select(step => $"{step.Status} · {step.Message}")),
            AllowCancel = true,
            Buttons = { TaskDialogButton.Close },
        };
        TaskDialog.ShowDialog(this, details, TaskDialogStartupLocation.CenterOwner);
    }

    void ClearProfileResult()
    {
        _resultProfile = null;
        _profileSteps = [];
        _profileResult.ForeColor = Theme.Dim;
        _profileResult.Text = IdleProfileLine;
        _tips.SetToolTip(_profileResult, null);
        _profileDetails.Visible = false;
    }

    /// <summary>The line under the cards while there is no apply result to show: what is in effect, and what a click does.</summary>
    string IdleProfileLine => Cfg.Suspended ? "Windows defaults are active. Select a profile to apply its settings."
        : Cfg.Find(Cfg.CurrentMode) is { } current ? $"{current.Name} is selected. Select a profile to apply its settings."
        : ProfilePrompt;

    void ShowOsd(string title, string subtitle)
    {
        if (!Cfg.ShowOsd) return;
        _osd ??= new OsdForm();
        _osd.ShowMessage(title, subtitle, Branding.ProfileColor(title));
    }

    internal void ShowBall(bool on)
    {
        Cfg = AppConfig.Update(c => c.HoverBall = on);
        SyncHoverBall();
        LoadControls();
    }

    void SyncHoverBall()
    {
        if (Cfg.HoverBall && _ball is null)
        {
            _ball = new HoverBall(this);
            _ball.FormClosed += (_, _) =>
            {
                _ball = null;
                if (_exiting || !Cfg.HoverBall) return;
                Cfg = AppConfig.Update(c => c.HoverBall = false);
                LoadControls();
            };
            _ball.Show();
            _ball.SetProfile(ActiveProfile);
            if (_last is not null) _ball.Update(_last);
        }
        else if (!Cfg.HoverBall) _ball?.Close();
        else _ball?.SetView(Cfg.HoverBallView);
    }

    internal async Task CycleProfileAsync()
    {
        int i = Cfg.Modes.FindIndex(x => x.Name.Equals(Cfg.CurrentMode, StringComparison.OrdinalIgnoreCase));
        await ApplyModeAsync(Cfg.Modes[(i + 1) % Cfg.Modes.Count]);
    }

    // ---- power-source change
    void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume) { BeginInvoke(() => _sustained?.OnResume()); return; }
        if (e.Mode != Microsoft.Win32.PowerModes.StatusChange) return;
        BeginInvoke(async () =>
        {
            string before = Cfg.CurrentMode;
            // The helper waits 8 s on AC, and 45 s on battery so a short unplug does not downgrade a running job.
            var settle = ModeManager.OnAc() ? TimeSpan.FromSeconds(12) : Core.Service.TuningHelper.BatteryDebounce + TimeSpan.FromSeconds(15);
            if (Core.Service.TuningHelper.IsInstalled) await Task.Delay(settle);
            else
            {
                if (!ModeManager.OnAc()) { await Task.Delay(Core.Service.TuningHelper.BatteryDebounce); if (ModeManager.OnAc()) return; }
                Cfg = AppConfig.Load();
                if (Cfg.AutoSwitch && !Cfg.Suspended && Cfg.Find(Cfg.ProfileFor(ModeManager.OnAc())) is { } target && target.Name != Cfg.CurrentMode)
                    await ApplyModeAsync(target, remember: false, notify: false);
            }
            Cfg = AppConfig.Load();
            if (Cfg.CurrentMode != before && !string.Equals(_resultProfile, Cfg.CurrentMode, StringComparison.OrdinalIgnoreCase)) ClearProfileResult();
            LoadControls();
            UpdateTrayIcon();
            Status($"Power source: {(ModeManager.OnAc() ? "AC" : "battery")} → {Cfg.CurrentMode}");
            if (Cfg.CurrentMode != before)
            {
                ShowOsd(Cfg.CurrentMode, ModeManager.OnAc() ? "Plugged in" : "On battery");
                _advanced?.Reload();
            }
        });
    }

    // ---- global hotkey (like G-Helper's Fn+F5)
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (ParseHotkey(Cfg.CycleHotkey) is (uint mods, uint vk) && !RegisterHotKey(Handle, HotkeyId, mods | 0x4000, vk))
            BeginInvoke(() => Status($"Hotkey {Cfg.CycleHotkey} is in use by another app"));
    }

    internal static (uint, uint)? ParseHotkey(string? spec)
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
                // A digit is the key on the top row ("Ctrl+Alt+1"). Enum.TryParse would read "1" as the numeric value of Keys
                // (1 is the left mouse button) and also accepts "-1", "0x41" and "A,B": only key names are taken.
                case [var digit] when char.IsAsciiDigit(digit): key = Keys.D0 + (digit - '0'); break;
                default:
                    if (!char.IsAsciiLetter(part[0]) || !part.All(char.IsAsciiLetterOrDigit) || !Enum.TryParse(part, true, out key)) return null;
                    break;
            }
        }
        return key == Keys.None ? null : (mods, (uint)key);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && (int)m.WParam == HotkeyId) _ = CycleProfileAsync();
        base.WndProc(ref m);
    }

    // ---- NVIDIA Battery Boost
    readonly ToolTip _tips = Theme.NewToolTip();
    DateTime _boostChecked;

    async Task RefreshBatteryBoostAsync()
    {
        _boostChecked = DateTime.Now;
        string why;
        try
        {
            using var nv = new NvAppClient();
            if (!await nv.ConnectAsync()) { _boost.Enabled = false; _tips.SetToolTip(_boost, "NVIDIA app not running (Battery Boost is controlled through it)"); return; }
            var st = await nv.GetBatteryBoostAsync();
            _loading = true;
            _boost.Enabled = st?.Supported == true;
            _boost.SetQuiet(st?.Enabled == true);
            why = st is null ? "NVIDIA app did not report Battery Boost" : "NVIDIA Battery Boost: caps game frame rates on battery";
        }
        catch (Exception e)
        {
            _boost.Enabled = false;
            why = $"NVIDIA app agent endpoint unavailable ({e.Message.Split('.')[0]}); retrying every minute";
        }
        finally { _loading = false; }
        _tips.SetToolTip(_boost, why);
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

    // ------------------------------------------------------------------ sampling
    static string F(double? v, string fmt = "0") => v is double d ? d.ToString(fmt, CultureInfo.InvariantCulture) : "–";

    readonly GpuClampCheck _clamp = new();
    readonly DisplayGuard _displayGuard = new();
    readonly SleepGuard _sleepGuard = new();
    readonly GpuFirst _gpuFirst = new();

    void Tick()
    {
        SensorSnapshot s;
        _hub.CpuPowerWanted = Visible || _ball is not null || Csv is not null;
        try { s = _hub.Sample(); } catch (Exception e) { Status(e.Message); return; }
        _last = s;
        var c = s.Cpu; var g = s.Gpu; var b = s.Battery;
        // On AC the battery gauge says nothing about the laptop's draw: graph the metered parts instead of an empty box.
        // Chosen by power source, not by whether the gauge reports a draw: a charger that tops up in bursts would
        // otherwise relabel the graph (and clear it) at every change.
        if (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline) _spark.Add(g?.PowerW, s.MaxThermalC, c.UtilPct, b?.SystemDrawW);
        else _spark.Add(g?.PowerW, s.MaxThermalC, c.UtilPct, BallReadings.From(s).MeteredW, "CPU+GPU");
        _ball?.Update(s);
        var tip = $"SparkHelper · {Cfg.CurrentMode}\nGPU {F(g?.PowerW, "0.0")} W · SoC {F(s.MaxThermalC)}°C" + (b?.SystemDrawW is double w ? $"\nSystem {w:0.0} W" : "");
        _tray.Text = tip.Length > 127 ? tip[..127] : tip;
        WriteCsv(s);
        CheckStalls();
        if (_displayGuard.Observe(g, DateTime.Now, Cfg.KeepDisplayOnGpuBusy) is string held) Status(held);
        try { if (_sleepGuard.Observe(g, s.Battery?.AcOnline, DateTime.Now, Cfg.NoSleepOnGpuBusy) is string sg) Status(sg); }
        catch (Exception e) { Status($"Sleep guard: {e.Message}"); }
        // Paused with the profiles after "Restore Windows defaults", like every other change SparkHelper makes.
        try { if (_gpuFirst.Observe(g, DateTime.Now, Cfg.GpuFirst && !Cfg.Suspended) is string gf) Status(gf); }
        catch (Exception e) { Status($"GPU first: {e.Message}"); }
        try { _sustained?.Observe(s); } catch (Exception e) { Status($"Sustained: {e.Message}"); }
        KeepBackgroundEfficient();
        UpdateSelfEfficiency();
        if (_clamp.Observe(g, Cfg.Suspended ? null : Cfg.Find(Cfg.CurrentMode), DateTime.Now) is string clamp)
        {
            Status(clamp);
            _tray.ShowBalloonTip(10_000, "GPU held at low clocks", clamp, ToolTipIcon.Warning);
        }
        if (!Visible) return;
        if (!_boost.Enabled && DateTime.Now - _boostChecked > TimeSpan.FromSeconds(60)) _ = RefreshBatteryBoostAsync();
        try { UpdateSustainedRow(); } catch (Exception e) { _sustainedRow.SetState("Not available"); System.Diagnostics.Debug.WriteLine(e.Message); }

        _cpu.Caption = c.Power?.Scope ?? "CPU load · watts unavailable";
        if (c.Power is { } cpuPower)
            _cpu.Set(F(cpuPower.Watts, "0.0"), "W", cpuPower.PCoreWatts is double pw && cpuPower.ECoreWatts is double ew
                ? $"Load {F(c.UtilPct)}% · P {F(pw, "0.0")} W · E {F(ew, "0.0")} W"
                : $"Load {F(c.UtilPct)}% · {cpuPower.Source}");
        else
            _cpu.Set(F(c.UtilPct), "%", $"P {F(c.PCoreUtilPct)}% · E {F(c.ECoreUtilPct)}% · {F(c.FreqMHz)} MHz");
        _gpu.Set(F(g?.PowerW, "0.0"), "W", g is null ? "n/a" : $"{g.ClockMHz} MHz · {g.UtilPct}% · {g.TempC}°C · P{g.PState}");
        // "SoC" only where a provider knows which zone that is; elsewhere this is simply the hottest ACPI zone.
        _soc.Caption = _sustained is { Support.Provider: null } ? "Hottest thermal zone" : "SoC temperature";
        _soc.Set(F(s.MaxThermalC, "0"), "°C", string.Join(" · ", s.ThermalZonesC.Select(z => $"{z.Key.Replace(@"\_TZ.", "")} {z.Value:0}")),
            s.MaxThermalC >= 90 ? Theme.Warn : null);
        if (b?.SystemDrawW is double sys)
        {
            _power.Caption = "System draw";
            // The card is narrow: the short split here, the full breakdown in its tooltip.
            var r = BallReadings.From(s);
            _power.Set(F(sys, "0.0"), "W", $"{b.Percent:0}% · {b.RemainingWh / Math.Max(1, sys):0.0} h left" +
                (r.UnmeteredW is double rest ? $" · {BallReadings.Format(rest)} W unmetered" : ""));
            PowerTip(r.Describe());
        }
        else
        {
            _power.Caption = "Battery";
            PowerTip(null);
            if (b is null) _power.Set("–", "", "No battery reported");
            else _power.Set(F(b.Percent), "%", b.Charging ? $"Charging {b.RateW:0.0} W" : b.AcOnline ? "On AC" : "On battery");
        }

        if (DateTime.Now - _memRefreshed > TimeSpan.FromSeconds(15))
        {
            _memRefreshed = DateTime.Now;
            var m = UnifiedMemory.Read(g);
            // The split planner and the firmware range describe an RTX Spark carve-out. With a discrete GPU the tile
            // shows its video memory and the planner is off.
            _memCaption.Text = m.Unified ? "Unified memory" : "GPU memory";
            _mem.Caption = m.Unified ? "GPU dedicated" : "Video memory";
            if (_plan.Enabled != m.Unified)
            {
                _plan.Enabled = m.Unified;
                _tips.SetToolTip(_plan, m.Unified ? null : "Only for unified-memory (RTX Spark) laptops, where the GPU's memory is carved out of system RAM.");
            }
            if (m.Unified)
            {
                var fw = AllocationStore.Get(Cfg, m).Info;
                _mem.Set(F(m.CarveoutGB, "0.0"), "GB",
                    $"Windows {m.OsVisibleGB:0.0} GB · GPU may borrow {F(m.SharedGpuGB, "0.0")} GB" + (fw.RestartPending ? $" · RESTART → {fw.CurrentMiB / 1024.0:0.#} GB" : ""),
                    fw.RestartPending ? Theme.Warn : null);
            }
            else _mem.Set(F(m.CarveoutGB, "0.0"), "GB", $"Windows {m.OsVisibleGB:0.0} GB · GPU may borrow {F(m.SharedGpuGB, "0.0")} GB");
            UpdateSubtitle();
        }
    }

    string? _powerTip;

    /// <summary>Sets the System draw card's tooltip only when its text changes, so an open tooltip doesn't flicker every tick.</summary>
    void PowerTip(string? text)
    {
        if (text == _powerTip) return;
        _powerTip = text;
        _tips.SetToolTip(_power, text);
    }

    DateTime _efficiencyApplied = DateTime.MinValue;
    DateTime _interactiveUntil = DateTime.MinValue;

    /// <summary>The user is about to look at something of ours (a click, a menu, a window): be a normal process for it.</summary>
    internal void Interactive()
    {
        _interactiveUntil = DateTime.Now.AddSeconds(8);
        Core.Power.SelfEfficiency.Set(false);
    }

    /// <summary>
    /// Efficiency mode for SparkHelper itself while it only sits in the tray (the hover ball and the OSD do not count
    /// as open windows). When the last window has closed, memory is given back once.
    /// </summary>
    void UpdateSelfEfficiency()
    {
        if (!Cfg.EfficiencyModeForSelf) { Core.Power.SelfEfficiency.Set(false); return; }
        bool open = DateTime.Now < _interactiveUntil
            || Application.OpenForms.Cast<Form>().Any(f => f.Visible && f is not HoverBall and not OsdForm);
        bool was = Core.Power.SelfEfficiency.Efficient;
        Core.Power.SelfEfficiency.Set(!open);
        if (!open && !was) _ = Task.Run(Core.Power.SelfEfficiency.Trim);
    }

    /// <summary>Re-applies Efficiency mode to the configured background apps every 30 s (Windows drops it on app restart).</summary>
    void KeepBackgroundEfficient()
    {
        if (DateTime.Now - _efficiencyApplied < TimeSpan.FromSeconds(30)) return;
        _efficiencyApplied = DateTime.Now;
        var apps = Cfg.EfficiencyApps;
        if (apps is not { Count: > 0 }) return;
        var list = apps.ToList();
        _ = Task.Run(() => { try { Core.Power.BackgroundEfficiency.Apply(list); } catch { } });
    }

    /// <summary>Alert when Windows records a display-driver stall, so it is not mistaken for SparkHelper misbehaving.</summary>
    void CheckStalls()
    {
        if (!Cfg.StallAlerts || DateTime.Now - _lastStallCheck < TimeSpan.FromSeconds(60)) return;
        _lastStallCheck = DateTime.Now;
        Task.Run(() => EventReport.Bursts(TimeSpan.FromMinutes(3))).ContinueWith(t =>
        {
            if (t.IsFaulted) return;
            var newest = t.Result.LastOrDefault();
            if (newest is null || newest.Start <= _lastStallSeen) return;
            _lastStallSeen = newest.Start;
            BeginInvoke(() =>
            {
                string why = newest.Preceding.Count == 0 ? "during GPU work" : $"after {newest.Preceding[^1][9..]}";
                Status($"Display driver stall recorded {why} (not SparkHelper) — see 'spark events'");
                _tray.ShowBalloonTip(4000, "Display driver stall recorded",
                    $"Windows logged a display-driver stall {why}. This is a driver/platform issue; run 'spark events' for details.", ToolTipIcon.Warning);
            });
        });
    }

    void WriteCsv(SensorSnapshot s)
    {
        if (Csv is null) return;
        var c = s.Cpu; var g = s.Gpu; var n = s.Npu; var b = s.Battery;
        string mode = Cfg.CurrentMode;
        if (mode.IndexOfAny([',', '"', '\r', '\n']) >= 0) mode = $"\"{mode.Replace("\"", "\"\"")}\"";
        // Missing values are empty fields (the UI's "–" would break numeric CSV parsing).
        Csv.WriteLine(string.Join(",", s.Time.ToString("o"), V(c.UtilPct, "0.0"), V(c.PCoreUtilPct, "0.0"), V(c.ECoreUtilPct, "0.0"), V(c.FreqMHz),
            V(g?.PowerW, "0.000"), g?.TempC, g?.ClockMHz, g?.UtilPct, V(n?.PowerW, "0.000"), V(b?.SystemDrawW, "0.000"), V(s.MaxThermalC, "0.0"), mode,
            V(c.Power?.Watts, "0.000"), c.Power?.Scope, c.Power?.Source));
        Csv.Flush();
    }

    internal static string V(double? v, string fmt = "0") => v is double d ? d.ToString(fmt, CultureInfo.InvariantCulture) : "";

    internal void ToggleCsv(bool on)
    {
        Csv?.Dispose(); Csv = null;
        if (!on) { Status("CSV logging off"); return; }
        Directory.CreateDirectory(AppConfig.LogFolder);
        var path = Path.Combine(AppConfig.LogFolder, $"sensors-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        Csv = new StreamWriter(path);
        Csv.WriteLine("time,cpu_util,p_util,e_util,cpu_mhz,gpu_w,gpu_c,gpu_mhz,gpu_util,npu_w,system_draw_w,thermal_max_c,mode,cpu_w,cpu_power_scope,cpu_power_source");
        Status($"Logging to {path}");
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        SyncSustainedOwner();
        // 1 s while open; in the tray 3 s on AC and 5 s on battery (each NVML poll can wake a power-gated GPU).
        _timer.Interval = Visible ? Math.Max(500, Cfg.RefreshMs)
                        : ModeManager.OnAc() ? Math.Max(3000, Cfg.RefreshMs * 3) : Math.Max(5000, Cfg.RefreshMs * 5);
        if (Visible) { _memRefreshed = DateTime.MinValue; Tick(); }
    }

    /// <param name="detail">Longer text for the tooltip (the line itself is one row high and cuts off).</param>
    internal void Status(string text, string? detail = null)
    {
        _status.Text = $"{DateTime.Now:HH:mm:ss}  {text}";
        _tips.SetToolTip(_status, detail ?? Theme.Wrap(_status.Text));
    }
}
