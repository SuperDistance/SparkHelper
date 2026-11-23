using System.Drawing.Drawing2D;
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
    readonly ToolTip _tips = new() { AutoPopDelay = 20000, InitialDelay = 300 };
    Label _support = null!, _platform = null!, _nvpcf = null!, _ac = null!, _pl = null!, _soc = null!, _gpu = null!, _temps = null!, _fan = null!,
          _class = null!, _modeLbl = null!, _approval = null!, _state = null!, _counts = null!, _lastRec = null!, _status = null!;
    FlatButton _monitor = null!, _oem = null!, _experimental = null!, _approve = null!, _stop = null!, _start = null!;
    PillToggle _dryRun = null!;
    Label _guards = null!;
    HistoryChart _chart = null!;
    bool _loading;

    public SustainedForm(MainForm main, SustainedHost host)
    {
        _main = main; _host = host;
        AutoScaleMode = AutoScaleMode.None;
        Text = "SparkHelper — Sustained performance";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false; MinimizeBox = true; ShowInTaskbar = false;
        BackColor = Theme.Bg; ForeColor = Theme.Fg;
        Font = new Font("Segoe UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(760, 640);
        Icon = main.Icon;
        BuildUi();
        float dpi = DeviceDpi / 96f;
        if (dpi > 1.01f) Scale(new SizeF(dpi, dpi));
        _timer.Tick += (_, _) => Refresh2();
        _host.EventRaised += OnEvent;
        Refresh2();
        _timer.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { _timer.Stop(); _host.EventRaised -= OnEvent; _tips.Dispose(); base.OnFormClosed(e); }
    protected override bool ShowFocusCues => false;

    void OnEvent(ControllerEvent e) { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { Status($"{e.Time:HH:mm:ss} {e.Message}"); _chart.Invalidate(); }); }

    T Add<T>(T c, int x, int y, int w, int h) where T : Control { c.SetBounds(x, y, w, h); Controls.Add(c); return c; }
    Label Line(int x, int y, int w, int h = 18, string tip = "", bool dim = false)
    {
        var l = Add(new Label { UseMnemonic = false, ForeColor = dim ? Theme.Dim : Theme.Fg, BackColor = Theme.Bg, AutoSize = false, AutoEllipsis = true,
                                Font = new Font("Segoe UI", dim ? 8f : 9f), AccessibleDescription = tip }, x, y, w, h);
        if (tip.Length > 0) _tips.SetToolTip(l, tip);
        return l;
    }

    void BuildUi()
    {
        const int L = 16, R = 396, CW = 348;
        // ---------------- Hardware (left)
        Add(new Caption("Hardware"), L, 12, 200, 16);
        _support = Line(L, 30, CW, 34, "Firmware writes are only possible on the exact HP OmniBook X 14 (board 8F22) with a BIOS and DSDT whose STPS handler was verified.");
        _platform = Line(L, 66, CW, 18, "Model, BIOS, Windows build and NVIDIA driver.", dim: true);
        _nvpcf = Line(L, 86, CW, 18, "NVIDIA Platform Controllers and Framework (ACPI\\NVDA0820) coordinates the SoC power budget with the firmware. SparkHelper only reports it.");
        _ac = Line(L, 106, CW, 18, "Automatic writes need AC power confirmed by Windows.");

        // ---------------- Budget vs consumption (left)
        Add(new Caption("Power budget vs. consumption"), L, 134, 300, 16);
        _pl = Line(L, 152, CW, 34, "PL1 is the SoC's sustained power LIMIT (budget), PL2 the short-term limit. They are not readable on Windows on this model and are never estimated.");
        _soc = Line(L, 188, CW, 18, "Measured power of the parts that have meters (CPU + GPU + NPU). This is consumption, not the limit.");
        _gpu = Line(L, 208, CW, 18, "GPU power, clock, utilisation and NVML clock-event reasons. 0x4 = normal power sharing, 0x400 = platform limit.");
        _temps = Line(L, 228, CW, 18, "SoC temperature from the HP thermal zone TSOC (firmware PTJK), GPU temperature from NVML, battery pack temperature from HP WMI (read by the tuning helper; no writes above the battery limit, default 45 °C).");
        _fan = Line(L, 248, CW, 18, "Fan speed is not exposed to Windows applications on this model.", dim: true);

        Add(new Caption("What limits the GPU"), L, 276, 300, 16);
        _class = Line(L, 294, CW, 70, "Classification over the last 2 minutes. 'Power sharing' at ~50 W GPU is normal; 'Platform limit' / 'Policy decline' is the HP power-policy reduction.");

        // ---------------- Mode (right)
        Add(new Caption("Mode"), R, 12, 200, 16);
        int bw = (CW - 16) / 3;
        _monitor = Add(new FlatButton { Text = "Monitor only", AccessibleDescription = "Telemetry and diagnosis only; no firmware writes." }, R, 30, bw, 30);
        _oem = Add(new FlatButton { Text = "OEM Performance", AccessibleDescription = "Select HP's Performance thermal profile once." }, R + bw + 8, 30, bw, 30);
        _experimental = Add(new FlatButton { Text = "Experimental", AccessibleDescription = "Re-send the HP profile when the power-policy decline is detected (guarded)." }, R + 2 * (bw + 8), 30, bw, 30);
        _monitor.Click += (_, _) => SetMode(SustainedMode.MonitorOnly);
        _oem.Click += (_, _) => SetMode(SustainedMode.OemPerformance);
        _experimental.Click += (_, _) => SetMode(SustainedMode.Experimental);
        _modeLbl = Line(R, 64, CW, 34, "", dim: true);
        _approval = Line(R, 100, CW - 120, 34, "Real writes need your explicit approval; until then the controller only logs what it would do (dry run).");
        _approve = Add(new FlatButton { Text = "Approve…" }, R + CW - 112, 102, 112, 28);
        _approve.Click += (_, _) => Approve();
        _dryRun = Add(new PillToggle { Text = "Dry run (log decisions, write nothing)" }, R, 138, CW, 28);
        _dryRun.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            bool dry = _dryRun.Checked;
            var c = SustainedManager.SetApproval(_host.Cfg.Sustained.ExperimentalApproved, dry);
            _host.InvalidateConfig(); _main.Cfg = c;
            Status(dry ? "Dry run on." : "Dry run off: the controller may write.");
        };

        // ---------------- Controller (right)
        Add(new Caption("Controller"), R, 176, 200, 16);
        _state = Line(R, 194, CW, 34, "DISABLED → MONITORING → ARMED → RECOVERING → COOLDOWN, plus THERMAL HOLD and FAULT.");
        _counts = Line(R, 230, CW, 18, "Writes requested, verified recoveries, failures and dry-run decisions since the app started.");
        _lastRec = Line(R, 250, CW, 34, "Last recovery attempt and how it was verified (GPU power and 0x400 before/after).", dim: true);
        _stop = Add(new FlatButton { Text = "Emergency stop", AccessibleDescription = "Stop all automatic writes now: monitor only, approval withdrawn." }, R, 290, (CW - 8) / 2, 32);
        _stop.Click += (_, _) => EmergencyStop();
        _start = Add(new FlatButton { Text = "Re-arm / acknowledge" }, R + (CW - 8) / 2 + 8, 290, (CW - 8) / 2, 32);
        _start.Click += (_, _) => { _host.Controller.Start(DateTime.Now); Status("Controller re-armed; revalidating telemetry."); };
        _guards = Line(R, 328, CW, 34, "", dim: true);

        // ---------------- History (full width)
        Add(new Caption("History — last 30 minutes"), L, 372, 300, 16);
        _chart = Add(new HistoryChart(_host.Controller) { AccessibleName = "GPU and measured SoC power history" }, L, 392, 760 - 2 * L, 170);
        _tips.SetToolTip(_chart, "Green: GPU W. Purple: measured CPU+GPU+NPU W. Red strip: NVML 0x400 platform limit. Vertical marks: writes (white), dry-run decisions (grey), recoveries (green), failures (red).");

        int b3 = (760 - 2 * L - 24) / 4;
        var export = Add(new FlatButton { Text = "Export diagnostics" }, L, 572, b3, 30);
        export.Click += (_, _) => { try { Status($"Wrote {_host.ExportDiagnostics()}"); } catch (Exception ex) { Status(ex.Message); } };
        var compare = Add(new FlatButton { Text = "Benchmark comparison…" }, L + b3 + 8, 572, b3, 30);
        compare.Click += (_, _) => CompareBenchmarks();
        var uv = Add(new FlatButton { Text = "GPU undervolt…", AccessibleDescription = "Read-only GPU voltage and V/F curve capability report." }, L + 2 * (b3 + 8), 572, b3, 30);
        uv.Click += (_, _) => ShowUndervoltReport();
        var folder = Add(new FlatButton { Text = "Open data folder" }, L + 3 * (b3 + 8), 572, b3, 30);
        folder.Click += (_, _) => { Directory.CreateDirectory(SustainedRecorder.Folder); try { System.Diagnostics.Process.Start("explorer.exe", SustainedRecorder.Folder); } catch { } };
        _status = Add(new Label { ForeColor = Theme.Faint, BackColor = Theme.Bg, Font = new Font("Segoe UI", 7.75f), AutoSize = false, AutoEllipsis = true }, L, 610, 760 - 2 * L, 18);
    }

    static string F(double? v, string f = "0.0") => v is double d ? d.ToString(f) : "–";

    void Refresh2()
    {
        _loading = true;
        try
        {
            var id = _host.Identity; var compat = _host.Compat; var cfg = _host.Cfg; var s = cfg.Sustained.Normalized();
            var ctl = _host.Controller;
            var last = ctl.History.Count > 0 ? ctl.History[^1] : null;
            _support.Text = $"{compat.Level switch { CompatibilityLevel.Validated => "✔ Validated", CompatibilityLevel.UnverifiedFirmware => "◐ Unverified firmware", _ => "✖ Unsupported" }}: {compat.Reason}";
            _support.ForeColor = compat.ControlAllowed ? Theme.Accent : Theme.Warn;
            _platform.Text = $"{id.Model} · board {id.Board} · BIOS {id.BiosVersion} · {id.OsVersion} · NVIDIA {id.NvidiaDriver ?? "–"}";
            _nvpcf.Text = $"NVPCF: {_host.Nvpcf.State} — {_host.Nvpcf.Summary}";
            _nvpcf.ForeColor = _host.Nvpcf.State == NvpcfState.Healthy ? Theme.Fg : Theme.Warn;
            _ac.Text = last?.OnAc switch { true => "AC adapter: connected", false => "AC adapter: on battery (no automatic writes)", _ => "AC adapter: unknown (no automatic writes)" };
            _pl.Text = "SoC PL1 / PL2 (budget): unavailable — not exposed to Windows on this model; never estimated.";
            _soc.Text = $"Measured SoC power (CPU+GPU+NPU): {F(last?.MeasuredSocW)} W   ·   CPU {F(last?.CpuW)} W";
            _gpu.Text = last is null ? "GPU: –" : $"GPU: {F(last.GpuW)} W · {last.GpuMhz?.ToString() ?? "–"} MHz · {F(last.GpuCoreMv, "0")} mV · {last.GpuUtil?.ToString() ?? "–"} % · P{last.PState?.ToString() ?? "–"} · {ClockEvents.Describe(last.Reasons)}";
            string battery = last?.BatteryTempC is double bt
                ? $"battery {bt:0} °C ({(DateTime.Now - last.BatteryTempAt!.Value).TotalSeconds:0} s ago)"
                : "battery –";
            _temps.Text = $"SoC {F(last?.SocTempC, "0")} °C ({last?.SocTempSource ?? "unavailable"}) · GPU {last?.GpuTempC?.ToString() ?? "–"} °C · {battery}";
            _temps.ForeColor = last?.SocTempC >= s.WarnC || last?.BatteryTempC >= s.BatteryMaxC - 3 ? Theme.Warn : Theme.Fg;
            _fan.Text = "Fan RPM: unavailable — not exposed to Windows applications on this model.";
            // The explanation already starts with the verdict; the short label is the accessible name.
            _class.Text = ctl.LastClassification is { } c ? c.Explanation : "Collecting samples…";
            _class.AccessibleName = ctl.LastClassification is { } k ? Label(k.Kind) : "Bottleneck";
            _class.ForeColor = ctl.LastClassification?.Kind is Bottleneck.PlatformLimit or Bottleneck.PolicyDecline or Bottleneck.Thermal ? Theme.Warn : Theme.Fg;
            _tips.SetToolTip(_platform, _platform.Text);

            foreach (var (b, m) in new[] { (_monitor, SustainedMode.MonitorOnly), (_oem, SustainedMode.OemPerformance), (_experimental, SustainedMode.Experimental) })
            {
                b.Primary = s.Mode == m;
                b.Enabled = m == SustainedMode.MonitorOnly || compat.ControlAllowed;
                b.Invalidate();
            }
            _modeLbl.Text = s.Mode switch
            {
                SustainedMode.MonitorOnly => "Telemetry, diagnosis and history only. This feature makes no firmware writes (profiles still apply their own fan mode).",
                SustainedMode.OemPerformance => "HP Performance thermal profile selected once for the current profile; no repeated writes.",
                _ => s.WritesEnabled ? "Re-sends the HP profile when the power-policy decline is detected, within the guards below."
                                     : "Dry run: decisions are logged and drawn on the chart; nothing is written.",
            };
            _approval.Text = s.ExperimentalApproved ? $"Approved{(s.DryRun ? " — dry run on" : " — writes enabled")}." : "Not approved: experimental writes are disabled (dry run).";
            _approve.Text = s.ExperimentalApproved ? "Withdraw" : "Approve…";
            _approve.Enabled = compat.ControlAllowed || s.ExperimentalApproved;
            _dryRun.SetQuiet(s.DryRun);
            _dryRun.Enabled = s.ExperimentalApproved;

            _state.Text = $"{ctl.State.ToString().ToUpperInvariant()}: {ctl.StateReason}";
            _state.ForeColor = ctl.State switch { ControllerState.Fault or ControllerState.ThermalHold => Theme.Warn, ControllerState.Recovering => Theme.Accent, _ => Theme.Fg };
            _guards.Text = $"Guards: AC only; no writes at SoC ≥{s.SuspendC:0} °C (resume after {s.ResumeHoldSec} s below {s.ResumeC:0} °C) or battery ≥{s.BatteryMaxC:0} °C; ≥{s.MinIntervalSec} s between writes; {s.MaxFailures} failures → fault.";
            _counts.Text = $"Writes {ctl.Attempts} · recovered {ctl.Successes} · failed {ctl.TotalFailures} · dry-run decisions {ctl.DryRunDecisions}";
            _lastRec.Text = ctl.LastRecovery is { } r ? $"{r.Time:HH:mm:ss} {r.Message}" : "No recovery attempts yet.";
            _start.Enabled = ctl.State is ControllerState.Fault or ControllerState.Disabled;
            _chart.Invalidate();
        }
        finally { _loading = false; }
    }

    static string Label(Bottleneck b) => b switch
    {
        Bottleneck.Idle => "Idle",
        Bottleneck.Unconstrained => "Unconstrained",
        Bottleneck.PowerShare => "Normal SoC power sharing",
        Bottleneck.PolicyDecline => "Platform power-policy decline in progress",
        Bottleneck.PlatformLimit => "Platform power-policy limit (0x400)",
        Bottleneck.Thermal => "Thermal limit",
        Bottleneck.ConfiguredCap => "Profile GPU clock cap",
        Bottleneck.OemQuietMode => "HP Cool/Quiet power-limited table",
        _ => b.ToString(),
    };

    void SetMode(SustainedMode m)
    {
        if (m == SustainedMode.Experimental && !_host.Cfg.Sustained.ExperimentalApproved)
            Status("Experimental mode starts in dry run. Approve to allow real writes.");
        var (cfg, msg) = SustainedManager.SetMode(m, _host.Compat);
        _host.InvalidateConfig(); _main.Cfg = cfg;
        if (m != SustainedMode.MonitorOnly) _host.Controller.Start(DateTime.Now);
        Status(msg);
        Refresh2();
    }

    void Approve()
    {
        var cfg = _host.Cfg;
        if (cfg.Sustained.ExperimentalApproved)
        {
            _main.Cfg = SustainedManager.SetApproval(false, true);
            _host.InvalidateConfig();
            Status("Approval withdrawn: dry run.");
            Refresh2();
            return;
        }
        if (MessageBox.Show(this, SustainedManager.ApprovalText + "\n\nApprove re-sending the HP thermal profile on this laptop?\n(It starts in dry run; turn dry run off to write.)",
                "Approve experimental sustained performance", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        _main.Cfg = SustainedManager.SetApproval(true, dryRun: true);
        _host.InvalidateConfig();
        Status("Approved (dry run on). Turn dry run off to let the controller write.");
        Refresh2();
    }

    void EmergencyStop()
    {
        _main.Cfg = SustainedManager.EmergencyStop();
        _host.InvalidateConfig();
        _host.Controller.EmergencyStop(DateTime.Now);
        Status("Emergency stop: monitor only, approval withdrawn, dry run on. HP firmware keeps its own thermal control.");
        Refresh2();
    }

    void CompareBenchmarks()
    {
        string dir = Path.Combine(SustainedRecorder.Folder, "bench");
        Directory.CreateDirectory(dir);
        using var dlg = new OpenFileDialog { InitialDirectory = dir, Filter = "Benchmark summaries|summary-*.json", Multiselect = true, Title = "Pick benchmark summaries to compare" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var runs = dlg.FileNames.Select(f => { try { return BenchSummary.Load(f); } catch { return null; } }).OfType<BenchSummary>().ToList();
        if (runs.Count == 0)
        {
            MessageBox.Show(this, "No summaries yet. Record one with, for example:\n\n  spark sustained bench --label baseline --minutes 30 --gemm\n  spark sustained bench --label qfn-c1 --minutes 30 --cmd \"<your QFN benchmark command>\"", "Benchmark comparison");
            return;
        }
        using var f = new Form { Text = "Benchmark comparison", ClientSize = new Size(900, 420), BackColor = Theme.Bg, StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false };
        f.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = false,
            Font = new Font("Consolas", 9f), BackColor = Theme.Card, ForeColor = Theme.Fg, Text = BenchSummary.CompareTable(runs).Replace("\n", "\r\n") });
        f.ShowDialog(this);
    }

    void Status(string s) => _status.Text = s;

    void ShowUndervoltReport()
    {
        var r = Core.Tuning.UndervoltProbe.Run();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Driver {r.Driver} · core voltage now {(r.CoreVoltageMv is double mv ? $"{mv:0} mV" : "not readable")}");
        sb.AppendLine();
        foreach (var p in r.Probes) sb.AppendLine($"{p.Interface,-5} {p.Call,-50} {p.StatusText,-26} {p.Finding}");
        if (r.Curve.Count > 0)
            sb.AppendLine("\r\nV/F curve (read-only): " + string.Join("  ", r.Curve.Where((_, i) => i % Math.Max(1, r.Curve.Count / 10) == 0).Select(v => $"{v.VoltageMv} mV @ {v.FreqMHz} MHz")));
        sb.AppendLine($"\r\n{r.Support}: {r.Verdict}\r\n\r\n{r.Alternative}\r\n\r\nNothing is written: there is no undervolt write path for N1X. See docs/UNDERVOLT.md.");
        using var f = new Form { Text = "GPU undervolt — capability report (read-only)", ClientSize = new Size(980, 420), BackColor = Theme.Bg, StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false };
        f.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = true,
            Font = new Font("Consolas", 9f), BackColor = Theme.Card, ForeColor = Theme.Fg, Text = sb.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n") });
        f.ShowDialog(this);
    }
}

/// <summary>30-minute history: GPU W, measured SoC W, 0x400 strip and controller decision marks.</summary>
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
        float left = 30, right = Width - 6, top = 16, bottom = Height - 18;
        double max = Math.Max(60, data.Select(s => Math.Max(s.GpuW ?? 0, s.MeasuredSocW ?? 0)).DefaultIfEmpty(0).Max() * 1.1);
        float X(DateTime t) => right - (float)((now - t).TotalSeconds / span.TotalSeconds) * (right - left);
        float Y(double w) => bottom - (float)(w / max) * (bottom - top);
        using (var grid = new Pen(Color.FromArgb(55, 55, 60)))
            for (int w = 0; w <= max; w += 20) { g.DrawLine(grid, left, Y(w), right, Y(w)); g.DrawString($"{w}", small, dim, 2, Y(w) - 6); }
        g.DrawString("W   (−30 min … now)", small, dim, left, 1);
        if (data.Count == 0) { g.DrawString("No samples yet.", Font, dim, left + 8, top + 20); return; }

        using (var red = new SolidBrush(Color.FromArgb(200, 220, 60, 60)))
            foreach (var s in data.Where(s => s.Busy && s.HasReason(ThrottleClassifier.Reliability)))
                g.FillRectangle(red, X(s.Time) - 1, bottom + 3, 3, 5);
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
        foreach (var (text, color) in new[] { ("0x400 limit", Color.FromArgb(220, 60, 60)), ("measured SoC W", Color.FromArgb(200, 120, 255)), ("GPU W", Color.FromArgb(118, 185, 0)) })
        {
            lx -= g.MeasureString(text, small).Width + 8;
            using var b = new SolidBrush(color);
            g.DrawString(text, small, b, lx, 1);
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
