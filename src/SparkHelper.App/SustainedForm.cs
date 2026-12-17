using System.Drawing.Drawing2D;
using SparkHelper.Core.Diagnostics;
using SparkHelper.Core.Config;
using SparkHelper.Core.Sensors;
using SparkHelper.Core.Sustained;

namespace SparkHelper.App;

/// <summary>
/// "Sustained performance" window: hardware support, power budget vs. measured consumption, bottleneck, mode, controller
/// state with emergency stop, 30-minute history, diagnostics export and benchmark comparison. Every value shown is a live
/// reading or marked unavailable.
/// </summary>
internal sealed class SustainedForm : Form
{
    readonly MainForm _main;
    readonly SustainedHost _host;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    readonly ToolTip _tips = Theme.NewToolTip();
    Label _support = null!, _platform = null!, _nvpcf = null!, _ac = null!, _pl = null!, _soc = null!, _gpu = null!, _temps = null!, _fan = null!,
          _class = null!, _classDetail = null!, _writeState = null!, _writeDetail = null!, _modeLbl = null!, _approval = null!, _counts = null!,
          _lastRec = null!, _status = null!;
    Button _monitor = null!, _oem = null!, _experimental = null!, _approve = null!, _start = null!;
    PillToggle _dryRun = null!;
    readonly Dictionary<LoadKind, FlatButton> _loadButtons = new();
    readonly ComboBox _loadTime = new() { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, AccessibleName = "Load test duration" };
    Label _loadLbl = null!;
    static readonly (string Text, int Seconds)[] LoadTimes = [("1 min", 60), ("5 min", 300), ("10 min", 600), ("30 min", 1800)];
    const string LoadHelp = "Full load on every CPU core, the GPU, or both for the chosen time, to test cooling and tuning. Expect fan noise and heat.";
    const string LoadTip = LoadHelp + " The firmware's own power and temperature limits stay in charge. The load ends by itself, with Stop, or when SparkHelper exits.";
    const string MemoryLoadTip = "The GPU copies 2 GB of buffers instead of computing: a load limited by memory traffic, like text generation with a local model. " +
        "On battery it draws far more than the GPU watts show. It ends by itself, with Stop, or when SparkHelper exits.";
    Label _guards = null!;
    HistoryChart _chart = null!;
    bool _loading;

    public SustainedForm(MainForm main, SustainedHost host)
    {
        _main = main; _host = host;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "SparkHelper — Sustained performance";
        ShowInTaskbar = false;
        BackColor = Theme.Bg; ForeColor = Theme.Fg;
        Font = new Font("Segoe UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(840, 880);
        MinimumSize = new Size(700, 460);
        Icon = main.Icon;
        BuildUi();
        ResumeLayout(true);
        _timer.Tick += (_, _) => Refresh2();
        _host.EventRaised += OnEvent;
        Refresh2();
        _timer.Start();
    }

    /// <summary>The window is taller than a 1080p screen at 150 %: keep it on screen (the middle part scrolls).</summary>
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Theme.FitToScreen(this);
    }

    /// <summary>Esc closes the window.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Theme.IsEscape(keyData)) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _host.EventRaised -= OnEvent;
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }

    void OnEvent(ControllerEvent e) { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { Status($"{e.Time:HH:mm:ss} {e.Message}"); _chart.Invalidate(); }); }

    static TableLayoutPanel Stack(DockStyle dock = DockStyle.Fill)
    {
        var panel = new TableLayoutPanel
        {
            Dock = dock, ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return panel;
    }

    static TableLayoutPanel Columns(params float[] weights)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, RowCount = 1, ColumnCount = weights.Length, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty
        };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        foreach (float weight in weights) panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, weight));
        return panel;
    }

    static void AddRow(TableLayoutPanel panel, Control control, RowStyle? style = null)
    {
        panel.RowStyles.Add(style ?? new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(control, 0, panel.RowCount++);
    }

    Label Line(TableLayoutPanel panel, string text = "", string tip = "", bool dim = false, int space = 4, float size = 0)
    {
        var label = new Label
        {
            Text = text, UseMnemonic = false, Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, space),
            ForeColor = dim ? Theme.Dim : Theme.Fg, AccessibleDescription = tip
        };
        if (size > 0) label.Font = new Font("Segoe UI Semibold", size);
        if (tip.Length > 0) _tips.SetToolTip(label, Theme.Wrap(tip));
        AddRow(panel, label);
        // A wrapping label inside an auto-sized table is measured as one line unless it knows its width, and the row
        // then came out too short: the last lines of the Hardware section were cut off. Its column's width is known.
        void Fit() => label.MaximumSize = new Size(Math.Max(60, panel.ClientSize.Width - panel.Padding.Horizontal - label.Margin.Horizontal), 0);
        panel.SizeChanged += (_, _) => Fit();
        Fit();
        return label;
    }

    Button ActionButton(string text, Action action, string description = "")
    {
        var button = new FlatButton
        {
            Text = text, AccessibleDescription = description, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(0, 30), Dock = DockStyle.Fill, Padding = new Padding(10, 0, 10, 0),
            Margin = Padding.Empty
        };
        if (description.Length > 0) _tips.SetToolTip(button, Theme.Wrap(description));
        button.Click += (_, _) => action();
        return button;
    }

    static void AddButtons(TableLayoutPanel panel, Button[] buttons, float[]? widths = null)
    {
        var row = Columns(widths ?? buttons.Select(_ => 100f / buttons.Length).ToArray());
        row.RowStyles[0] = new RowStyle(SizeType.Absolute, 36);
        row.Margin = new Padding(0, 0, 0, 6);
        for (int i = 0; i < buttons.Length; i++)
        {
            buttons[i].Margin = new Padding(0, 0, i == buttons.Length - 1 ? 0 : 8, 0);
            row.Controls.Add(buttons[i], i, 0);
        }
        AddRow(panel, row);
    }

    void BuildUi()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(layout);

        var overview = Columns(54, 46);
        overview.BackColor = Theme.Card;
        overview.Padding = new Padding(12);
        overview.Margin = new Padding(0, 0, 0, 12);
        AddRow(layout, overview);
        var bottleneck = Stack();
        bottleneck.Margin = new Padding(0, 0, 16, 0);
        overview.Controls.Add(bottleneck, 0, 0);
        Line(bottleneck, "GPU bottleneck", size: 10);
        _class = Line(bottleneck, size: 15);
        Line(bottleneck, "Based on the last 2 minutes of samples.", dim: true, space: 0);

        var writes = Stack();
        overview.Controls.Add(writes, 1, 0);
        Line(writes, "Automatic firmware writes", size: 10);
        _writeState = Line(writes, size: 15);
        _writeDetail = Line(writes, dim: true);
        _start = ActionButton("Re-arm controller", () =>
        {
            _host.Controller.Acknowledge(DateTime.Now);
            Refresh2();
        }, "Restarts automatic recovery after a fault. The controller checks conditions for 30 seconds first.");
        _start.Dock = DockStyle.None;
        _start.Anchor = AnchorStyles.Left;
        AddRow(writes, _start);
        var stop = ActionButton("Emergency stop", EmergencyStop, "Stops automatic profile writes, withdraws approval, and switches to Monitor only.");
        stop.Dock = DockStyle.None;
        stop.Anchor = AnchorStyles.Left;
        stop.FlatAppearance.BorderColor = Theme.Warn;
        AddRow(writes, stop);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty, TabStop = false };
        AddRow(layout, scroll, new RowStyle(SizeType.Percent, 100));
        var body = Stack(DockStyle.Top);
        body.Padding = new Padding(0, 0, 10, 0);
        scroll.Controls.Add(body);
        var details = Columns(50, 50);
        details.Margin = new Padding(0, 0, 0, 8);
        AddRow(body, details);

        var readings = Stack();
        readings.Margin = new Padding(0, 0, 18, 0);
        details.Controls.Add(readings, 0, 0);
        Line(readings, "Live readings", size: 11);
        _classDetail = Line(readings, tip: "GPU limit inferred from telemetry.", dim: true, space: 8);
        _gpu = Line(readings, tip: "GPU power, clock, core voltage, load, power state (P0 is fastest, P8 idle) and the reasons the driver gives for holding clocks back. " +
            "Power sharing is normal: the GPU and CPU share one budget. Platform limit means the firmware has lowered that budget.");
        _soc = Line(readings, tip: "Measured power of the parts with meters, including the CPU, GPU and NPU.");
        _temps = Line(readings, tip: "SoC temperature from thermal sensors, GPU temperature from NVML, and battery pack temperature from the tuning helper.");
        _pl = Line(readings, tip: "PL1 is the SoC's sustained power limit and PL2 its short-term limit. This laptop's firmware does not let apps read them or the fan speed.", dim: true, space: 10);
        _fan = Line(readings, dim: true, space: 0);
        _fan.Visible = false;
        Line(readings, "Hardware", size: 11);
        _support = Line(readings, tip: "Firmware writes require a sustained provider validated for this laptop and firmware.");
        _platform = Line(readings, tip: "Model, BIOS, Windows build and NVIDIA driver.", dim: true);
        _nvpcf = Line(readings, tip: "NVPCF, NVIDIA Platform Controllers and Framework (ACPI\\NVDA0820), is the driver that agrees the SoC power budget with the firmware. If it is not running, the GPU stays at a low power limit.");
        _ac = Line(readings, tip: "Automatic writes require Windows to confirm AC power.");

        var controller = Stack();
        details.Controls.Add(controller, 1, 0);
        Line(controller, "Performance mode", size: 11);
        _monitor = ActionButton("Monitor only", () => SetMode(SustainedMode.MonitorOnly), "Collects telemetry and shows the GPU bottleneck.");
        _oem = ActionButton("OEM Performance", () => SetMode(SustainedMode.OemPerformance), "Selects the OEM performance thermal profile once.");
        _experimental = ActionButton("Experimental", () => SetMode(SustainedMode.Experimental), "Re-sends the active thermal preset when the power-policy decline is detected and automatic writes are enabled.");
        AddButtons(controller, [_monitor, _oem, _experimental], [31, 42, 27]);
        _modeLbl = Line(controller, dim: true);

        var approval = Columns(70, 30);
        approval.Margin = new Padding(0, 0, 0, 4);
        AddRow(controller, approval);
        _approval = new Label { AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, 8, 0) };
        approval.Controls.Add(_approval, 0, 0);
        _approve = ActionButton("Approve…", Approve, "Manage approval for automatic writes in Experimental mode.");
        approval.Controls.Add(_approve, 1, 0);
        _dryRun = new PillToggle
        {
            Text = "Dry run (log decisions only)", Dock = DockStyle.Fill, Height = 28, MinimumSize = new Size(0, 28), Margin = new Padding(0, 2, 0, 10),
            AccessibleDescription = "While dry run is on, Experimental mode only records when it would re-send the thermal preset. Turn it off to let the controller write."
        };
        _tips.SetToolTip(_dryRun, Theme.Wrap(_dryRun.AccessibleDescription));
        AddRow(controller, _dryRun);   // auto-sized row: no gap while the switch is hidden (before approval)
        _dryRun.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            bool dry = _dryRun.Checked;
            var c = SustainedManager.SetApproval(_host.Support, _host.Cfg.Sustained.ApprovedFor(_host.Support.Provider?.Id), dry);
            _host.InvalidateConfig(); _main.Cfg = c;
            Status(dry ? "Dry run on." : "Dry run off.");
            Refresh2();
        };
        Line(controller, "Recovery activity", size: 11);
        _counts = Line(controller, tip: "Writes requested, verified recoveries, failures and dry-run decisions since the app started.");
        _lastRec = Line(controller, tip: "Last recovery attempt and verification using the provider’s telemetry before and after the write.", dim: true);
        _guards = Line(controller, dim: true, space: 10);

        Line(controller, "Load test", size: 11);
        var load = Columns(23, 19, 19, 23, 16);
        load.RowStyles[0] = new RowStyle(SizeType.Absolute, 36);
        load.Margin = new Padding(0, 0, 0, 6);
        int column = 0;
        foreach (var kind in new[] { LoadKind.Both, LoadKind.Cpu, LoadKind.Gpu, LoadKind.GpuMemory })
        {
            var button = (FlatButton)ActionButton(LoadTest.Name(kind), () => ToggleLoad(kind), kind == LoadKind.GpuMemory ? MemoryLoadTip : LoadTip);
            button.Margin = new Padding(0, 0, 6, 0);
            _loadButtons[kind] = button;
            load.Controls.Add(button, column++, 0);
        }
        foreach (var (text, _) in LoadTimes) _loadTime.Items.Add(text);
        _loadTime.SelectedIndex = 1;
        _loadTime.BackColor = Theme.Card;
        _loadTime.ForeColor = Theme.Fg;
        _loadTime.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _loadTime.Margin = Padding.Empty;
        _tips.SetToolTip(_loadTime, "How long the load runs before it stops by itself.");
        load.Controls.Add(_loadTime, column, 0);
        AddRow(controller, load);
        _loadLbl = Line(controller, LoadHelp, dim: true, space: 6);
        _loadLbl.AccessibleName = "Load test status";
        _loadLbl.MinimumSize = new Size(0, 36);   // two lines, so the chart below does not jump when the text changes

        Line(body, "History · last 30 minutes", size: 11);
        const string legend = "Green shows GPU power. Purple shows CPU+GPU+NPU power (memory and the rest of the laptop have no meter). The red strip along the bottom marks when the driver reported the platform limit (NVML reason 0x400). Vertical marks show writes (white), dry-run decisions (grey), recoveries (green), or failures (red).";
        _chart = new HistoryChart(_host.Controller)
        {
            AccessibleName = "GPU and CPU+GPU+NPU power history", AccessibleDescription = legend,
            Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10), TabStop = false
        };
        _tips.SetToolTip(_chart, Theme.Wrap(legend));
        AddRow(body, _chart, new RowStyle(SizeType.Absolute, 156));

        var diagnostics = Stack();
        diagnostics.Margin = new Padding(0, 10, 0, 0);
        AddRow(layout, diagnostics);
        Line(diagnostics, "Diagnostics", size: 11);
        const string compareHelp = "Hold Ctrl to select two or more summary-*.json files from spark sustained bench.";
        Line(diagnostics, compareHelp, dim: true, space: 6);
        var compare = ActionButton("Compare benchmarks…", CompareBenchmarks, compareHelp);
        var export = ActionButton("Export diagnostics", () =>
        {
            try { Status($"Wrote {_host.ExportDiagnostics()}"); }
            catch (Exception ex) { Status(ex.Message); }
        }, "Writes one text file with the hardware identity, settings, controller events and recent samples, to attach to a bug report.");
        var voltage = ActionButton("GPU voltage report…", ShowVoltageReport, "Read-only GPU voltage and V/F curve capability report.");
        var folder = ActionButton("Open data folder", () =>
        {
            try
            {
                Directory.CreateDirectory(SustainedRecorder.Folder);
                // Opened through the shell, like the settings data folder: no executable is looked up by bare name.
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SustainedRecorder.Folder) { UseShellExecute = true });
            }
            catch (Exception ex) { Status(ex.Message); }
        }, "Opens the folder with the recorded samples, benchmark summaries and exported diagnostics.");
        AddButtons(diagnostics, [compare, export, voltage, folder]);
        _status = Line(diagnostics, dim: true, space: 0);
        _status.AccessibleName = "Status";
        _status.Visible = false;
    }

    static string F(double? v, string f = "0.0") => v is double d ? d.ToString(f) : "–";

    /// <summary>
    /// The driver's reasons for holding GPU clocks back, in words. The NVML names stay in the CLI and the logs
    /// ("SwPowerCap", "Reliability"); here "Reliability" would read like a fault and is what the chart calls the platform limit.
    /// </summary>
    static string Reasons(ulong? reasons)
    {
        string text = Core.Sensors.ClockEvents.Describe(reasons);
        if (reasons is null) return "limit reasons unavailable";
        if (reasons == 0) return "no limit reported";
        (string Nvml, string Words)[] names =
        [
            ("SwPowerCap", "power sharing"), ("Reliability", "platform limit"), ("SwThermal", "thermal limit"), ("HwThermal", "thermal limit (hardware)"),
            ("HwSlowdown", "hardware slowdown"), ("HwPowerBrake", "power brake"), ("AppClocks", "clock cap"), ("Idle", "idle"),
            ("SyncBoost", "sync boost"), ("DisplayClock", "display clock"),
        ];
        return string.Join(" + ", text.Split(',').Select(name => names.FirstOrDefault(n => n.Nvml == name.Trim()).Words ?? name.Trim()).Distinct());
    }

    void Refresh2()
    {
        _loading = true;
        try
        {
            var id = _host.Identity; var compat = _host.Compat; var cfg = _host.Cfg; var s = cfg.Sustained.ForProvider(_host.Support.Provider?.Id);
            var ctl = _host.Controller;
            var last = ctl.History.Count > 0 ? ctl.History[^1] : null;
            _support.Text = $"{compat.Level switch { CompatibilityLevel.Validated => "✔ Validated", CompatibilityLevel.UnverifiedFirmware => "◐ Unverified firmware", _ => "✖ Unsupported" }}: {compat.Reason}";
            _support.ForeColor = compat.ControlAllowed ? Theme.Accent : Theme.Warn;
            _platform.Text = $"{id.Model} · board {id.Board} · BIOS {id.BiosVersion} · {id.OsVersion} · NVIDIA {id.NvidiaDriver ?? "–"}";
            _nvpcf.Text = $"NVIDIA power framework (NVPCF): {_host.Nvpcf.State} — {_host.Nvpcf.Summary}";
            _nvpcf.ForeColor = _host.Nvpcf.State == NvpcfState.Healthy ? Theme.Fg : Theme.Warn;
            _ac.Text = last?.OnAc switch { true => "AC adapter: connected", false => "AC adapter: on battery (no automatic writes)", _ => "AC adapter: unknown (no automatic writes)" };
            _pl.Text = "SoC power limits (PL1 / PL2) and fan RPM are not exposed to apps on this platform.";
            _soc.Text = $"Metered CPU+GPU+NPU: {F(last?.MeasuredSocW)} W (memory, screen and the rest unmetered)   ·   CPU cores {F(last?.CpuW)} W";
            _gpu.Text = last is null ? "GPU: –" : $"GPU: {F(last.GpuW)} W · {last.GpuMhz?.ToString() ?? "–"} MHz · {F(last.GpuCoreMv, "0")} mV · {last.GpuUtil?.ToString() ?? "–"} % · P{last.PState?.ToString() ?? "–"} · {Reasons(last.Reasons)}";
            string battery = last?.BatteryTempC is double bt
                ? $"battery {bt:0} °C ({(DateTime.Now - last.BatteryTempAt!.Value).TotalSeconds:0} s ago)"
                : "battery –";
            _temps.Text = $"SoC {F(last?.SocTempC, "0")} °C ({last?.SocTempSource ?? "unavailable"}) · GPU {last?.GpuTempC?.ToString() ?? "–"} °C · {battery}";
            _temps.ForeColor = last?.SocTempC >= s.WarnC || last?.BatteryTempC >= s.BatteryMaxC - 3 ? Theme.Warn : Theme.Fg;
            _fan.Text = "Fan RPM · not exposed to apps on this platform";
            _class.Text = ctl.LastClassification is { } c ? Label(c.Kind) : "Collecting samples…";
            _classDetail.Text = ctl.LastClassification?.Explanation ?? "";
            _class.ForeColor = ctl.LastClassification?.Kind is Bottleneck.PlatformLimit or Bottleneck.PolicyDecline or Bottleneck.Thermal ? Theme.Warn : Theme.Fg;
            (_writeState.Text, _writeDetail.Text, _writeState.ForeColor) = Summary(s, compat, ctl);
            foreach (var (b, m) in new[] { (_monitor, SustainedMode.MonitorOnly), (_oem, SustainedMode.OemPerformance), (_experimental, SustainedMode.Experimental) })
            {
                b.Enabled = m == SustainedMode.MonitorOnly || compat.ControlAllowed;
                // Selected is drawn (accent border) and reported to screen readers as checked, not shown by colour alone.
                if (b is FlatButton choice) choice.Selected = s.Mode == m;
            }
            _modeLbl.Text = s.Mode switch
            {
                SustainedMode.MonitorOnly => "Monitor only collects telemetry and diagnoses GPU limits. The selected profile still controls fan mode.",
                SustainedMode.OemPerformance => "OEM Performance selects the OEM performance thermal profile once.",
                _ => "Experimental selects the OEM performance thermal profile when enabled. Automatic re-sends require approval and dry run off.",
            };
            _approval.Text = s.ExperimentalApproved ? "Experimental writes approved" : "Approval required for Experimental writes";
            _approve.Text = s.ExperimentalApproved ? "Withdraw" : "Approve…";
            _approve.Enabled = compat.ControlAllowed || s.ExperimentalApproved;
            _dryRun.Checked = s.DryRun;
            _dryRun.Visible = s.ExperimentalApproved;
            _dryRun.Enabled = compat.ControlAllowed;

            _guards.Text = $"AC only · SoC below {s.SuspendC:0}\u00a0°C · Battery below {s.BatteryMaxC:0}\u00a0°C{Environment.NewLine}" +
                $"At least {s.MinIntervalSec}\u00a0s between writes · Stops after {s.MaxFailures} consecutive failures";
            _tips.SetToolTip(_guards, $"SoC thermal hold clears after {s.ResumeHoldSec} s below {s.ResumeC:0} °C.");
            _counts.Text = $"Writes {ctl.Attempts} · recovered {ctl.Successes} · failed {ctl.TotalFailures} · dry-run decisions {ctl.DryRunDecisions}";
            _lastRec.Text = ctl.LastRecovery is { } r ? $"{r.Time:HH:mm:ss} {r.Message}" : "No recovery attempts yet.";
            _start.Visible = ctl.State == ControllerState.Fault && compat.ControlAllowed && s.Mode == SustainedMode.Experimental;
            _chart.Invalidate();
        }
        finally { _loading = false; }
        UpdateLoad();
    }

    static (string State, string Detail, Color Color) WriteSummary(SustainedSettings settings, Compatibility compat, SustainedController ctl)
    {
        return ctl.State switch
        {
            ControllerState.Disabled => ("Off · Emergency stop", "To restart, select Experimental, approve writes and turn off Dry run.", Theme.Warn),
            ControllerState.Recovering => (settings.WritesEnabled && compat.ControlAllowed ? "On · Recovering" : "Off · Checking recovery", ctl.StateReason, Theme.Warn),
            _ when settings.Mode == SustainedMode.MonitorOnly => ("Off · Monitor only", "Monitoring telemetry.", Theme.Fg),
            _ when !compat.ControlAllowed => ("Off · Platform unsupported", compat.Reason, Theme.Warn),
            _ when settings.Mode == SustainedMode.OemPerformance => ("Off · OEM Performance", "This mode selects the OEM performance profile once.", Theme.Fg),
            ControllerState.ThermalHold => (settings.WritesEnabled ? "Paused · Thermal hold" : "Off · Thermal hold", ctl.StateReason, Theme.Warn),
            ControllerState.Fault => (settings.WritesEnabled ? "Paused · Controller fault" : "Off · Controller fault", ctl.StateReason, Theme.Warn),
            _ when !settings.WritesEnabled => ("Off · Dry run", "The controller logs when it would re-send the active thermal preset.", Theme.Fg),
            ControllerState.Armed when ctl.LastClassification?.Kind == Bottleneck.ConfiguredCap
                => ("On · GPU clock cap", "Automatic recovery waits while the active profile’s GPU clock cap is holding clocks.", Theme.Fg),
            ControllerState.Armed => ("On · Armed", ctl.StateReason, Theme.Warn),
            ControllerState.Cooldown => ("On · Cooling down", ctl.StateReason, Theme.Warn),
            _ => ("Paused · Checking conditions", ctl.StateReason, Theme.Fg),
        };
    }

    internal static string Label(Bottleneck b) => b switch
    {
        Bottleneck.Idle => "No sustained GPU load",
        Bottleneck.Unconstrained => "No limit reported",
        Bottleneck.PowerShare => "Normal SoC power sharing",
        Bottleneck.PolicyDecline => "Platform power-policy decline",
        Bottleneck.UnconfirmedPlatformLimit => "Platform limit signal unconfirmed",
        Bottleneck.PlatformLimit => "Platform power-policy limit",
        Bottleneck.Thermal => "Thermal limit",
        Bottleneck.ConfiguredCap => "Profile GPU clock cap",
        Bottleneck.OemQuietMode => "OEM preset power limit",
        _ => b.ToString(),
    };

    /// <summary>
    /// The headline and one-sentence reason shown for automatic writes, here and on the dashboard. While the controller
    /// waits, the headline names what it waits for ("Paused · Charger at its limit") instead of "Checking conditions".
    /// </summary>
    internal static (string State, string Detail, Color Color) Summary(SustainedSettings settings, Compatibility compat, SustainedController ctl)
    {
        var (state, detail, color) = WriteSummary(settings, compat, ctl);
        if (state == "Paused · Checking conditions")
        {
            (string Prefix, string Headline)[] waits =
            [
                ("charger at its limit", "Paused · Charger at its limit"), ("charger unstable", "Paused · Charger unstable"),
                ("on battery", "Paused · On battery"), ("AC status unknown", "Paused · AC status unknown"),
                ("SoC temperature unavailable", "Paused · No SoC temperature"),
            ];
            foreach (var (prefix, headline) in waits)
                if (detail.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { state = headline; color = Theme.Warn; break; }
        }
        else if (state == "On · Armed") color = Theme.Accent;   // the healthy state: watching, nothing wrong
        return (state, Theme.Sentence(detail), color);
    }

    /// <summary>Starts a load of this kind, or stops the one in progress (its button then reads "Stop").</summary>
    void ToggleLoad(LoadKind kind)
    {
        if (LoadTestRunner.Running) LoadTestRunner.Stop();
        else if (LoadTestRunner.Start(kind, LoadTimes[Math.Max(0, _loadTime.SelectedIndex)].Seconds) is string problem) Status(problem);
        UpdateLoad();
    }

    void UpdateLoad()
    {
        var current = LoadTestRunner.Current;
        foreach (var (kind, button) in _loadButtons)
        {
            bool mine = current?.Kind == kind;
            button.Text = mine ? "Stop" : LoadTest.Name(kind);
            button.Selected = mine;
            button.Enabled = current is null || mine;
        }
        _loadTime.Enabled = current is null;
        string text = current is { } run
            ? $"{LoadTest.Name(run.Kind)} load running · {(int)run.Left.TotalMinutes}:{run.Left.Seconds:00} left."
            : LoadTestRunner.LastOutcome ?? LoadHelp;
        if (_loadLbl.Text != text) _loadLbl.Text = text;
        _loadLbl.ForeColor = current is not null ? Theme.Fg : Theme.Dim;
    }

    void SetMode(SustainedMode m)
    {
        bool startsDry = m == SustainedMode.Experimental && !_host.Cfg.Sustained.ApprovedFor(_host.Support.Provider?.Id);
        var (cfg, msg, success) = SustainedManager.SetMode(m, _host.Support);
        _host.InvalidateConfig(); _main.Cfg = cfg;
        if (m != SustainedMode.MonitorOnly && success) _host.Controller.Start(DateTime.Now);
        // Both messages: the note about dry run used to be overwritten by the result in the same call.
        Status(startsDry && success ? $"{msg} Experimental mode starts in dry run: approve to allow real writes." : msg);
        Refresh2();
    }

    void Approve()
    {
        var cfg = _host.Cfg;
        var support = _host.Support;
        if (cfg.Sustained.ApprovedFor(support.Provider?.Id))
        {
            _main.Cfg = SustainedManager.SetApproval(null, false, true);
            _host.InvalidateConfig();
            Status("Approval withdrawn: dry run.");
            Refresh2();
            return;
        }
        if (!support.Available) { Status(support.Compatibility.Reason); return; }
        if (MessageBox.Show(this, support.Provider!.ApprovalText + "\n\nApprove re-sending the active thermal preset on this laptop?\n(It starts in dry run; turn dry run off to write.)",
                "Approve experimental sustained performance", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (!_host.Support.Available || _host.Support.Provider?.Id != support.Provider.Id)
        {
            Status("Sustained provider changed. Review support before approving.");
            Refresh2();
            return;
        }
        _main.Cfg = SustainedManager.SetApproval(support, true, dryRun: true);
        _host.InvalidateConfig();
        Status("Approved (dry run on). Turn dry run off to let the controller write.");
        Refresh2();
    }

    void EmergencyStop()
    {
        _main.Cfg = SustainedManager.EmergencyStop();
        _host.InvalidateConfig();
        _host.Controller.EmergencyStop(DateTime.Now);
        Status("Emergency stop: monitor only, approval withdrawn, dry run on. System firmware keeps its own thermal control.");
        Refresh2();
    }

    void CompareBenchmarks()
    {
        string dir = Path.Combine(SustainedRecorder.Folder, "bench");
        using var dlg = new OpenFileDialog
        {
            InitialDirectory = dir, Filter = "Benchmark summaries|summary-*.json", Multiselect = true,
            Title = "Select benchmark summary files"
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var runs = new List<BenchSummary>();
        var unreadable = new List<string>();
        foreach (string path in dlg.FileNames)
        {
            if (ReadBenchmarkSummary(path) is { } run) runs.Add(run);
            else unreadable.Add(Path.GetFileName(path));
        }
        if (unreadable.Count > 0)
        {
            string names = string.Join(Environment.NewLine, unreadable.Take(5));
            if (unreadable.Count > 5) names += $"{Environment.NewLine}and {unreadable.Count - 5} more";
            MessageBox.Show(this, $"Select two or more valid summary files to compare. These files are unreadable or have no benchmark data.\n\n{names}",
                "Benchmark comparison", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (runs.Count < 2)
        {
            MessageBox.Show(this, "Hold Ctrl to select at least two summary-*.json files. To record another run, use spark sustained bench.",
                "Benchmark comparison", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        ShowReport("Benchmark comparison", BenchSummary.CompareTable(runs), wordWrap: false);
    }

    static BenchSummary? ReadBenchmarkSummary(string path)
    {
        try
        {
            var summary = BenchSummary.Load(path);
            return summary is { Checkpoints.Count: > 0 } && !string.IsNullOrWhiteSpace(summary.Label)
                && summary.Checkpoints.All(p => !string.IsNullOrWhiteSpace(p?.At)) ? summary : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    void Status(string s)
    {
        _status.Text = s;
        _status.Visible = s.Length > 0;
    }

    void ShowVoltageReport()
    {
        var r = Core.Tuning.UndervoltProbe.Run();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Driver {r.Driver} · core voltage now {(r.CoreVoltageMv is double mv ? $"{mv:0} mV" : "not readable")}");
        sb.AppendLine();
        foreach (var p in r.Probes) sb.AppendLine($"{p.Interface,-5} {p.Call,-50} {p.StatusText,-26} {p.Finding}");
        if (r.Curve.Count > 0)
            sb.AppendLine("\r\nV/F curve (read-only): " + string.Join("  ", r.Curve.Where((_, i) => i % Math.Max(1, r.Curve.Count / 10) == 0).Select(v => $"{v.VoltageMv} mV @ {v.FreqMHz} MHz")));
        sb.AppendLine($"\r\n{r.Support}: {r.Verdict}\r\n\r\n{r.Alternative}\r\n\r\nThis is a read-only capability report. See docs/UNDERVOLT.md.");
        ShowReport("GPU voltage and V/F curve report", sb.ToString(), wordWrap: true);
    }

    void ShowReport(string title, string text, bool wordWrap)
    {
        using var report = new Form
        {
            AutoScaleDimensions = new SizeF(96F, 96F), AutoScaleMode = AutoScaleMode.Dpi,
            Text = title, ClientSize = new Size(800, 420), BackColor = Theme.Bg, StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false
        };
        report.Controls.Add(new TextBox
        {
            Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = wordWrap ? ScrollBars.Vertical : ScrollBars.Both,
            WordWrap = wordWrap, Font = new Font("Consolas", 9f), BackColor = Theme.Card, ForeColor = Theme.Fg,
            AccessibleName = title, Text = text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine)
        });
        report.ShowDialog(this);
    }
}

/// <summary>30-minute history: GPU W, CPU+GPU+NPU W, 0x400 strip and controller decision marks.</summary>
internal sealed class HistoryChart : Control
{
    readonly SustainedController _ctl;
    public HistoryChart(SustainedController ctl)
    {
        _ctl = ctl;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(32, 32, 36);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var data = _ctl.History.ToList();
        using var small = new Font(Font.FontFamily, 7.5f);
        using var dim = new SolidBrush(Color.FromArgb(150, 150, 155));
        var now = data.Count > 0 ? data[^1].Time : DateTime.Now;
        var span = SustainedController.HistoryLength;
        float scale = Theme.S(this);
        float left = 30 * scale, right = Width - 6 * scale, top = 16 * scale, bottom = Height - 18 * scale;
        double max = Math.Max(60, data.Select(s => Math.Max(s.GpuW ?? 0, s.MeasuredSocW ?? 0)).DefaultIfEmpty(0).Max() * 1.1);
        float X(DateTime t) => right - (float)((now - t).TotalSeconds / span.TotalSeconds) * (right - left);
        float Y(double w) => bottom - (float)(w / max) * (bottom - top);
        using (var grid = new Pen(Color.FromArgb(55, 55, 60)))
            for (int w = 0; w <= max; w += 20) { g.DrawLine(grid, left, Y(w), right, Y(w)); g.DrawString($"{w}", small, dim, 2 * scale, Y(w) - 6 * scale); }
        g.DrawString("W   (−30 min … now)", small, dim, left, scale);
        if (data.Count == 0) { g.DrawString("No samples yet.", Font, dim, left + 8 * scale, top + 20 * scale); return; }

        using (var red = new SolidBrush(Color.FromArgb(200, 220, 60, 60)))
            foreach (var s in data.Where(s => s.Busy && s.HasReason(ThrottleClassifier.Reliability)))
                g.FillRectangle(red, X(s.Time) - scale, bottom + 3 * scale, 3 * scale, 5 * scale);
        foreach (var ev in _ctl.Events.Where(x => now - x.Time <= span && x.Kind is "write" or "dry-run" or "recovered" or "failed"))
        {
            var c = ev.Kind switch { "write" => Color.White, "dry-run" => Color.Gray, "recovered" => Color.FromArgb(118, 185, 0), _ => Color.FromArgb(230, 70, 70) };
            using var pen = new Pen(c, 1) { DashStyle = ev.Kind == "dry-run" ? DashStyle.Dot : DashStyle.Solid };
            g.DrawLine(pen, X(ev.Time), top, X(ev.Time), bottom);
        }
        Series(g, data, s => s.MeasuredSocW, Color.FromArgb(200, 120, 255), X, Y);
        Series(g, data, s => s.GpuW, Color.FromArgb(118, 185, 0), X, Y);
        // Legend, right-aligned, measured so the entries never overlap at any DPI.
        float lx = right;
        foreach (var (text, color) in new[] { ("Platform limit", Color.FromArgb(220, 60, 60)), ("CPU+GPU+NPU W", Color.FromArgb(200, 120, 255)), ("GPU W", Color.FromArgb(118, 185, 0)) })
        {
            lx -= g.MeasureString(text, small).Width + 8 * scale;
            using var b = new SolidBrush(color);
            g.DrawString(text, small, b, lx, scale);
        }
    }

    static void Series(Graphics g, List<SustainedSample> data, Func<SustainedSample, double?> f, Color c, Func<DateTime, float> x, Func<double, float> y)
    {
        using var pen = new Pen(c, 1.5f);
        var pts = new List<PointF>();
        DateTime? prev = null;
        foreach (var s in data)
        {
            bool gap = prev is DateTime p && s.Time - p > TimeSpan.FromSeconds(20);
            if (f(s) is not double v || gap) { if (pts.Count > 1) g.DrawLines(pen, pts.ToArray()); pts.Clear(); }
            if (f(s) is double w) pts.Add(new PointF(x(s.Time), y(w)));
            prev = s.Time;
        }
        if (pts.Count > 1) g.DrawLines(pen, pts.ToArray());
    }
}
