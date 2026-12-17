using SparkHelper.Core;
using SparkHelper.Core.Config;
using SparkHelper.Core.Sensors;
using SparkHelper.Core.Sustained;

namespace SparkHelper.Cli;

/// <summary>`spark sustained …`: OEM sustained-performance diagnostics, modes, controller and benchmark harness.</summary>
internal static class SustainedCommand
{
    public const string Help = """
      spark sustained status               platform, NVPCF, live telemetry, bottleneck, controller settings
      spark sustained diag [--out file]    export diagnostics JSON (10 s of telemetry)
      spark sustained mode monitor|oem|experimental
      spark sustained approve --i-understand [--live]   allow experimental writes (dry run unless --live)
      spark sustained revoke | stop        withdraw approval / emergency stop (monitor only, dry run)
      spark sustained guard [--warn C] [--suspend C] [--resume C] [--battery C] [--interval s] [--rate N/h] [--keepalive on|off] [--charger W]   thermal guards, write pacing, charger pause (0 = off, the default)
      spark sustained watch [--minutes N]  run the controller in this console (records telemetry + events)
      spark sustained bench --label NAME [--minutes 30] [--gemm] [--cmd "..."] [--epp 0-100] [--out dir]
      spark sustained compare summary1.json summary2.json ...
      spark sustained resend [--reason text]  re-send the thermal preset once now (same guards as the controller)
      spark sustained replay telemetry.csv  re-run the classifier and controller (dry run) on recorded telemetry
    """;

    public static async Task<int> RunAsync(string[] args)
    {
        var a = args.Select(x => x.Trim()).ToList();
        string sub = a.Count > 0 ? a[0].ToLowerInvariant() : "status";
        string? Opt(string n) { int i = a.IndexOf(n); return i >= 0 && i + 1 < a.Count ? a[i + 1] : null; }
        bool Flag(string n) => a.Contains(n);
        try
        {
            switch (sub)
            {
                case "status": await Status(); return 0;
                case "diag": await Diag(Opt("--out")); return 0;
                case "mode": return Mode(a.Count > 1 ? a[1] : null);
                case "approve":
                    var support = SustainedProviderRegistry.BuiltIn.Resolve(PlatformIdentity.Read());
                    if (!support.Available) { Console.WriteLine(support.Compatibility.Reason); return 2; }
                    Console.WriteLine(support.Provider!.ApprovalText);
                    if (!Flag("--i-understand")) { Console.WriteLine("\nRe-run with --i-understand to approve (add --live to write; otherwise dry run)."); return 2; }
                    var c = SustainedManager.SetApproval(support, true, dryRun: !Flag("--live"));
                    Console.WriteLine($"\nApproved. Dry run: {c.Sustained.DryRun}. Mode: {c.Sustained.Mode} (set it with 'spark sustained mode experimental').");
                    return 0;
                case "revoke": SustainedManager.SetApproval(null, false, true); Console.WriteLine("Approval withdrawn; dry run on."); return 0;
                case "stop": SustainedManager.EmergencyStop(); Console.WriteLine("Emergency stop: monitor only, approval withdrawn, dry run on. The tray app stops writing at its next sample."); return 0;
                case "guard": return Guard(Opt("--warn"), Opt("--suspend"), Opt("--resume"), Opt("--interval"), Opt("--battery"), Opt("--rate"), Opt("--keepalive"), Opt("--charger"));
                case "resend": return await Resend(Opt("--reason") ?? "manual re-send");
                case "watch": await Watch(double.TryParse(Opt("--minutes"), out var m) ? m : 0); return 0;
                case "bench": return await Bench(Opt("--label") ?? "run", double.TryParse(Opt("--minutes"), out var bm) ? bm : 30, Opt("--cmd"),
                                                 Flag("--gemm"), uint.TryParse(Opt("--epp"), out var e) ? Math.Min(e, 100) : null, Opt("--out"));
                case "compare":
                    var runs = a.Skip(1).Where(File.Exists).Select(BenchSummary.Load).OfType<BenchSummary>().ToList();
                    if (runs.Count == 0) { Console.WriteLine("usage: spark sustained compare summary-*.json ..."); return 2; }
                    Console.Write(BenchSummary.CompareTable(runs));
                    return 0;
                case "replay": return Replay(a.Count > 1 ? a[1] : null);
                default: Console.WriteLine(Help); return 2;
            }
        }
        catch (Exception ex) { Console.Error.WriteLine($"error: {ex.Message}"); return 1; }
    }

    static async Task<List<SustainedSample>> Sample(int count, ISustainedProvider? provider, int intervalMs = 2000)
    {
        using var hub = new SensorHub(cpuPower: true);
        await hub.WaitForCpuPowerAsync(TimeSpan.FromSeconds(6));
        var list = new List<SustainedSample>();
        for (int i = 0; i < count; i++) { if (i > 0) await Task.Delay(intervalMs); list.Add(SustainedSample.From(hub.Sample(), provider)); }
        return list;
    }

    static async Task Status()
    {
        var id = PlatformIdentity.Read();
        var support = SustainedProviderRegistry.BuiltIn.Resolve(id);
        var compat = support.Compatibility;
        var nv = NvpcfHealth.Read();
        var cfg = AppConfig.Load();
        var s = cfg.Sustained.ForProvider(support.Provider?.Id);
        var samples = await Sample(3, support.Provider);
        var last = samples[^1];
        var mode = cfg.Find(cfg.CurrentMode);
        string F(double? v, string f = "0.0") => v is double d ? d.ToString(f) : "–";
        Console.WriteLine($"Platform    {id.Manufacturer} {id.Model} | board {id.Board} | BIOS {id.BiosVersion} | {id.OsVersion} | {id.Architecture} | NVIDIA {id.NvidiaDriver ?? "–"}");
        Console.WriteLine($"Provider    {support.Provider?.Id ?? "none"}\nSupport     {compat.Level}: {compat.Reason}");
        Console.WriteLine($"NVPCF       {nv.State}: {nv.Summary}");
        Console.WriteLine($"Power       {(last.OnAc is bool ac ? ac ? "AC" : "battery" : "unknown")} | profile {(cfg.Suspended ? "Windows defaults" : cfg.CurrentMode)} | thermal preset {SustainedDiagnostics.ConfiguredThermalPreset(mode)} (configured; live read needs admin)");
        Console.WriteLine($"PL1 / PL2   unavailable: {SustainedSample.Pl1Unavailable}");
        Console.WriteLine($"Metered     CPU+GPU+NPU {F(last.MeasuredSocW)} W (not PL1; memory, screen and the rest unmetered) | CPU cores {F(last.CpuW)} W");
        Console.WriteLine($"SoC temp    {F(last.SocTempC)} °C ({last.SocTempSource ?? "–"})");
        Console.WriteLine($"GPU         {F(last.GpuW)} W | {last.GpuMhz?.ToString() ?? "–"} MHz | util {last.GpuUtil?.ToString() ?? "–"} % | {last.GpuTempC?.ToString() ?? "–"} °C | P{last.PState?.ToString() ?? "–"} | {ClockEvents.Describe(last.Reasons)}");
        Console.WriteLine($"Fan         unavailable: {SustainedSample.FanUnavailable}");
        var bat = HelperState.Load().Battery;
        Console.WriteLine(bat is { TempC: double bt } ? $"Battery     {bt:0} °C (read by the tuning helper {(DateTime.Now - bat.At).TotalMinutes:0.#} min ago; limit for writes {s.BatteryMaxC:0} °C)"
                        : $"Battery     temperature not read yet (the tuning helper reads it on each run)");
        var flow = Core.Platform.BatteryCharge.Read();
        if (last.OnAc == true && flow.ChargeW is double chg)
            Console.WriteLine(s.ChargerPauseW <= 0
                ? flow.DischargeW is >= 1
                    ? $"Charger     the battery supplies {flow.DischargeW:0.0} W on AC; the charger pause is off, re-sends allowed"
                    : $"Charger     {chg:0.0} W into the battery; the charger pause is off, re-sends allowed"
                : flow.DischargeW is >= 1
                ? $"Charger     maxed out: the battery supplies {flow.DischargeW:0.0} W on AC, automatic re-sends wait (`spark sustained guard --charger 0` turns the pause off)"
                : chg >= s.ChargerPauseW
                ? $"Charger     {chg:0.0} W into the battery: automatic re-sends wait until charging drops below {s.ChargerPauseW:0} W (`spark sustained guard --charger W` changes the limit, 0 turns the pause off)"
                : $"Charger     {chg:0.0} W into the battery: below the {s.ChargerPauseW:0} W limit, re-sends allowed");
        var cls = support.Classify(samples, mode?.GpuMaxClockMHz, mode?.ThermalPreset);
        Console.WriteLine($"Bottleneck  {cls.Kind}: {cls.Explanation}  (3 samples; `spark sustained watch` classifies over 2 min)");
        Console.WriteLine($"Controller  mode {s.Mode} | approved {s.ExperimentalApproved} | dry run {s.DryRun} | interval ≥{s.MinIntervalSec} s | warn {s.WarnC:0} °C, hold {s.SuspendC:0} °C, resume <{s.ResumeC:0} °C, battery <{s.BatteryMaxC:0} °C");
        var h = HelperState.Load();
        if (h.LastReassertResult is { } r) Console.WriteLine($"Last re-send {r.At:yyyy-MM-dd HH:mm:ss}: {(r.Ok ? "OK" : "not done")} – {r.Message}");
    }

    static async Task Diag(string? outPath)
    {
        Console.WriteLine("Collecting 10 s of telemetry…");
        var identity = PlatformIdentity.Read();
        var samples = await Sample(6, SustainedProviderRegistry.BuiltIn.Resolve(identity).Provider);
        var doc = SustainedDiagnostics.Build(identity, NvpcfHealth.Read(), AppConfig.Load(), samples, null, HelperState.Load());
        Console.WriteLine($"Wrote {SustainedDiagnostics.Export(doc, outPath)}");
    }

    /// <summary>Sets the controller's thermal guard / write interval; values are clamped to the validated ranges.</summary>
    static int Guard(string? warn, string? suspend, string? resume, string? interval, string? battery = null, string? rate = null, string? keepAlive = null, string? charger = null)
    {
        static double? D(string? v) => double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
        var cfg = AppConfig.Update(c =>
        {
            if (D(suspend) is double su) c.Sustained.SuspendC = su;
            if (D(resume) is double re) c.Sustained.ResumeC = re;
            if (D(warn) is double wa) c.Sustained.WarnC = wa;
            if (D(interval) is double iv) c.Sustained.MinIntervalSec = (int)iv;
            if (D(battery) is double ba) c.Sustained.BatteryMaxC = ba;
            if (D(rate) is double ra) c.Sustained.MaxWritesPerHour = (int)ra;
            if (D(charger) is double ch) c.Sustained.ChargerPauseW = ch;
            if (keepAlive?.ToLowerInvariant() is "on" or "true") c.Sustained.KeepAlive = true;
            else if (keepAlive?.ToLowerInvariant() is "off" or "false") c.Sustained.KeepAlive = false;
            var n = c.Sustained.Normalized();   // store the clamped values, so what is saved is what runs
            c.Sustained.SuspendC = n.SuspendC; c.Sustained.ResumeC = n.ResumeC; c.Sustained.WarnC = n.WarnC; c.Sustained.MinIntervalSec = n.MinIntervalSec;
            c.Sustained.BatteryMaxC = n.BatteryMaxC; c.Sustained.MaxWritesPerHour = n.MaxWritesPerHour; c.Sustained.ChargerPauseW = n.ChargerPauseW;
        });
        var s = cfg.Sustained;
        Console.WriteLine($"Guard: warning {s.WarnC:0} °C, no writes at ≥{s.SuspendC:0} °C, resume after {s.ResumeHoldSec} s below {s.ResumeC:0} °C; battery limit {s.BatteryMaxC:0} °C; ≥{s.MinIntervalSec} s between writes; ≤{s.MaxWritesPerHour}/h (paced every {s.PacedIntervalSec} s); keep-alive {(s.KeepAlive ? "on" : "off")}; {(s.ChargerPauseW > 0 ? $"charger pause on: no re-sends while the battery charges at ≥{s.ChargerPauseW:0} W or loses charge on AC" : "charger pause off")}.");
        Console.WriteLine("Ranges: suspend 85–95 °C, resume 75–90 °C (≤ suspend − 3), warning 80 °C–suspend, battery 40–50 °C, interval 30–900 s, charger 5–100 W (0 = off).");
        return 0;
    }

    static int Mode(string? word)
    {
        SustainedMode? m = word?.ToLowerInvariant() switch
        {
            "monitor" or "monitor-only" => SustainedMode.MonitorOnly,
            "oem" or "oem-performance" => SustainedMode.OemPerformance,
            "experimental" or "sustained" => SustainedMode.Experimental,
            _ => null,
        };
        if (m is null) { Console.WriteLine("usage: spark sustained mode monitor|oem|experimental"); return 2; }
        var (_, msg, success) = SustainedManager.SetMode(m.Value, SustainedProviderRegistry.BuiltIn.Resolve(PlatformIdentity.Read()));
        Console.WriteLine(msg);
        return success ? 0 : 2;
    }

    /// <summary>
    /// One re-send now, through the tuning helper (or directly when elevated). The elevated side applies every guard of the
    /// automatic controller (Experimental + approval + dry run off, AC, SoC and battery limits, minimum interval).
    /// </summary>
    static async Task<int> Resend(string reason)
    {
        var support = SustainedProviderRegistry.BuiltIn.Resolve(PlatformIdentity.Read());
        if (!support.Available) { Console.WriteLine($"not available: {support.Compatibility.Reason}"); return 2; }
        IProfileReasserter writer = Elevation.IsElevated ? new DirectReasserter() : new HelperReasserter();
        var ticket = writer.Start(support.Provider!.Id, reason, DateTime.Now);
        if (!ticket.Accepted) { Console.WriteLine($"not started: {ticket.Message}"); return 1; }
        for (var until = DateTime.Now + SustainedController.HelperTimeout; DateTime.Now < until; await Task.Delay(250))
            if (writer.Poll(ticket, DateTime.Now) is { } r) { Console.WriteLine($"{r.At:HH:mm:ss.fff} {(r.Ok ? "OK" : "FAILED")}: {r.Message}"); return r.Ok ? 0 : 1; }
        Console.WriteLine("no result from the tuning helper within 60 s");
        return 1;
    }

    /// <summary>The same controller as the tray app, in the console. Writes go through the tuning helper (or directly when elevated).</summary>
    static async Task Watch(double minutes)
    {
        var support = SustainedProviderRegistry.BuiltIn.Resolve(PlatformIdentity.Read());
        IProfileReasserter writer = Elevation.IsElevated ? new DirectReasserter() : new HelperReasserter();
        var ctl = new SustainedController(writer, () => AppConfig.Load().Sustained, () => support,
            () => { var c = AppConfig.Load(); return c.Suspended ? 0 : c.Find(c.CurrentMode)?.GpuMaxClockMHz; },
            () => { var c = AppConfig.Load(); return c.Suspended ? null : c.Find(c.CurrentMode)?.ThermalPreset; });
        using var rec = new SustainedRecorder();
        ctl.EventRaised += e => { rec.Write(e); Console.WriteLine($"{e.Time:HH:mm:ss} [{e.Kind}] {e.Message}"); };
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        Console.WriteLine($"{support.Compatibility.Level}: {support.Compatibility.Reason}\nRecording to {rec.CsvPath} (Ctrl+C to stop)");
        using var hub = new SensorHub(cpuPower: true);
        var start = DateTime.Now;
        int n = 0;
        while (!cts.IsCancellationRequested && (minutes <= 0 || DateTime.Now - start < TimeSpan.FromMinutes(minutes)))
        {
            var s = SustainedSample.From(hub.Sample(), support.Provider);
            ctl.Observe(s);
            rec.Write(s, ctl.LastClassification?.Kind, ctl.State);
            if (n++ % 15 == 0)
                Console.WriteLine($"{s.Time:HH:mm:ss} {ctl.State,-11} GPU {s.GpuW,5:0.0} W {s.GpuMhz,4} MHz util {s.GpuUtil,3}% SoC {s.SocTempC,4:0} °C  {ctl.LastClassification?.Kind}");
            try { await Task.Delay(AppConfig.Load().Sustained.Normalized().SampleSec * 1000, cts.Token); } catch (TaskCanceledException) { }
        }
        Console.WriteLine($"Stopped. Attempts {ctl.Attempts}, recovered {ctl.Successes}, failed {ctl.TotalFailures}, dry-run decisions {ctl.DryRunDecisions}.");
    }

    /// <summary>Offline: recorded telemetry (recorder CSV format) through the classifier and a dry-run controller.</summary>
    static int Replay(string? path)
    {
        if (path is null || !File.Exists(path)) { Console.WriteLine("usage: spark sustained replay telemetry.csv"); return 2; }
        var samples = ReadCsv(path);
        if (samples.Count == 0) { Console.WriteLine("no samples"); return 2; }
        var ids = samples.Select(s => s.ProviderId).Distinct().ToArray();
        if (ids.Length > 1) { Console.WriteLine("Replay requires a recording from a single sustained provider."); return 2; }
        var provider = SustainedProviderRegistry.BuiltIn.FindForReplay(ids[0] ?? "");
        if (ids[0] is not null && provider is null) { Console.WriteLine($"Unknown recorded provider: {ids[0]}"); return 2; }
        var replaySupport = new SustainedSupport(provider, provider is null
            ? new(CompatibilityLevel.Unsupported, "monitor-only recording") : new(CompatibilityLevel.Validated, "offline replay"));
        Console.WriteLine($"Recorded provider: {provider?.Id ?? "none"} (offline dry run)");
        var ctl = new SustainedController(new NoReasserter(),
            () => new SustainedSettings { Mode = SustainedMode.Experimental, ExperimentalApproved = false },
            () => replaySupport);
        ctl.EventRaised += e => { if (e.Kind is "dry-run" or "warning") Console.WriteLine($"{e.Time:HH:mm:ss} [{e.Kind}] {e.Message}"); };
        string? lastKind = null; DateTime lastPrint = DateTime.MinValue;
        foreach (var s in samples)
        {
            ctl.Observe(s);
            string kind = ctl.LastClassification!.Kind.ToString();
            if (kind != lastKind || s.Time - lastPrint >= TimeSpan.FromMinutes(1))
            {
                Console.WriteLine($"{s.Time:HH:mm:ss} {kind,-14} GPU {s.GpuW,5:0.0} W {s.GpuMhz,4} MHz util {s.GpuUtil,3}% SoC {(s.SocTempC is double t ? $"{t:0}" : "–"),3} °C  {ctl.State}: {ctl.StateReason}");
                lastKind = kind; lastPrint = s.Time;
            }
        }
        Console.WriteLine($"{samples.Count} samples, {samples[0].Time:HH:mm:ss}–{samples[^1].Time:HH:mm:ss}; dry-run decisions {ctl.DryRunDecisions}.");
        Console.WriteLine("Time in class: " + string.Join(", ", BenchSummary.ClassShares(samples, replaySupport).Select(kv => $"{kv.Key} {kv.Value:P0}")));
        return 0;
    }

    /// <summary>Reads a SustainedRecorder CSV; empty fields stay null.</summary>
    internal static List<SustainedSample> ReadCsv(string path)
    {
        var lines = File.ReadAllLines(path);
        if (lines.Length == 0) return [];   // an empty file has no header and no samples
        var head = lines[0].Split(',').Select((n, i) => (n, i)).ToDictionary(x => x.n.Trim(), x => x.i);
        string? G(string[] f, string n) => head.TryGetValue(n, out int i) && i < f.Length && f[i].Trim().Length > 0 ? f[i].Trim() : null;
        double? D(string[] f, string n) => G(f, n) is string v && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
        var list = new List<SustainedSample>();
        foreach (var line in lines.Skip(1))
        {
            var f = line.Split(',');
            if (G(f, "time") is not string ts || !DateTime.TryParse(ts, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var t)) continue;
            ulong? reasons = G(f, "reasons") is string r ? Convert.ToUInt64(r.Replace("0x", ""), 16) : null;
            list.Add(new(t.Kind == DateTimeKind.Utc ? t.ToLocalTime() : t, G(f, "ac") is string ac ? ac == "1" : null,
                D(f, "gpu_w"), (uint?)D(f, "gpu_mhz"), (uint?)D(f, "gpu_util"), (uint?)D(f, "gpu_c"), (int?)D(f, "pstate"), reasons,
                D(f, "cpu_w"), D(f, "npu_w"), D(f, "soc_c"), D(f, "soc_c") is null ? null : "recorded") { BatteryTempC = D(f, "battery_c"), BatteryChargeW = head.ContainsKey("charge_w") ? D(f, "charge_w") : null, BatteryDischargeW = head.ContainsKey("discharge_w") ? D(f, "discharge_w") : null, BatteryMwh = head.ContainsKey("battery_mwh") ? D(f, "battery_mwh") : null,
                    ProviderId = head.ContainsKey("sustained_provider") ? G(f, "sustained_provider") : HpN1xSustainedProvider.ProviderId });
        }
        return list;
    }

    static async Task<int> Bench(string label, double minutes, string? cmd, bool gemm, uint? epp, string? outDir)
    {
        if (cmd is null && !gemm) { Console.WriteLine("Give a workload: --gemm (fp16 GEMM in WSL) and/or --cmd \"your QFN benchmark command\"."); return 2; }
        outDir ??= Path.Combine(SustainedRecorder.Folder, "bench");
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        var sum = await SustainedBenchRunner.RunAsync(label, minutes, cmd, gemm, epp, outDir, Console.WriteLine, cts.Token);
        Console.WriteLine();
        Console.Write(BenchSummary.CompareTable(new[] { sum }));
        Console.WriteLine("Time in class: " + string.Join(", ", sum.TimeInClass.Select(kv => $"{kv.Key} {kv.Value:P0}")));
        Console.WriteLine($"Summary: {Path.Combine(outDir, "summary-*.json")} | telemetry: {sum.CsvPath}");
        return 0;
    }
}
