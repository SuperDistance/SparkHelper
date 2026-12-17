using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Sustained;

/// <summary>Telemetry averaged around one point of a sustained run (e.g. "5 min").</summary>
public sealed record BenchCheckpoint(string At, int Samples, double? GpuW, double? GpuMhz, double? MeasuredSocW, double? SocC,
                                     double? GpuC, double Reliability, double? Tflops);

public sealed record BenchSummary(
    string Label, DateTime Start, double Minutes, string? Command, string? Workload, uint? EppAc, string Profile, string FanMode,
    IReadOnlyList<BenchCheckpoint> Checkpoints, IReadOnlyDictionary<string, double> TimeInClass, string CsvPath)
{
    public static readonly (string Name, double Min)[] Points = { ("start", 0.5), ("2 min", 2), ("5 min", 5), ("10 min", 10), ("15 min", 15), ("20 min", 20), ("30 min", 30) };

    /// <summary>Checkpoints are ±30 s averages of real samples; a point past the end of the run is left out.</summary>
    public static IReadOnlyList<BenchCheckpoint> ComputeCheckpoints(IReadOnlyList<SustainedSample> s, DateTime start,
                                                            IReadOnlyList<(DateTime T, double V)>? tflops = null)
    {
        var list = new List<BenchCheckpoint>();
        double total = s.Count == 0 ? 0 : (s[^1].Time - start).TotalMinutes;
        foreach (var (name, min) in Points.Append(("end", total)))
        {
            if (min > total + 0.25 || (name == "end" && Points.Any(p => Math.Abs(p.Min - total) < 0.5))) continue;
            var mid = start + TimeSpan.FromMinutes(min);
            var w = s.Where(x => Math.Abs((x.Time - mid).TotalSeconds) <= 30).ToList();
            if (w.Count == 0) continue;
            double? A(Func<SustainedSample, double?> f) { var v = w.Select(f).Where(x => x is not null).Select(x => x!.Value).ToList(); return v.Count == 0 ? null : Math.Round(v.Average(), 1); }
            var busy = w.Where(x => x.Busy).ToList();
            double rel = busy.Count == 0 ? 0 : Math.Round(busy.Count(x => x.HasReason(ThrottleClassifier.Reliability)) / (double)busy.Count, 2);
            var tf = tflops?.Where(t => Math.Abs((t.T - mid).TotalSeconds) <= 30).Select(t => t.V).ToList();
            list.Add(new(name == "end" ? $"end ({total:0.0} min)" : name, w.Count, A(x => x.GpuW), A(x => x.GpuMhz), A(x => x.MeasuredSocW),
                A(x => x.SocTempC), A(x => x.GpuTempC), rel, tf is { Count: > 0 } ? Math.Round(tf.Average(), 1) : null));
        }
        return list;
    }

    /// <summary>Share of the run spent in each classification (120 s sliding window, like the controller).</summary>
    public static IReadOnlyDictionary<string, double> ClassShares(IReadOnlyList<SustainedSample> s, SustainedSupport? support = null)
    {
        var counts = new Dictionary<string, int>();
        for (int i = 0; i < s.Count; i++)
        {
            var w = s.Where(x => x.Time <= s[i].Time && s[i].Time - x.Time <= SustainedController.ClassifyWindow).ToList();
            string k = (support?.Classify(w, null, null) ?? ThrottleClassifier.Classify(w)).Kind.ToString();
            counts[k] = counts.GetValueOrDefault(k) + 1;
        }
        return counts.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value / (double)Math.Max(1, s.Count), 3));
    }

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
    public static BenchSummary? Load(string path) => JsonSerializer.Deserialize<BenchSummary>(File.ReadAllText(path));

    public static string CompareTable(IReadOnlyList<BenchSummary> runs)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("run                  point       GPU W   MHz   CPU+GPU+NPU  SoC C  0x400  TFLOPS");
        foreach (var r in runs)
            foreach (var c in r.Checkpoints)
                sb.AppendLine($"{Trim(r.Label, 20),-20} {c.At,-11} {F(c.GpuW),6} {F(c.GpuMhz, "0"),5} {F(c.MeasuredSocW),11} {F(c.SocC),6} {c.Reliability,5:P0} {F(c.Tflops),7}");
        return sb.ToString();
        static string F(double? v, string fmt = "0.0") => v is double d ? d.ToString(fmt, CultureInfo.InvariantCulture) : "-";
        static string Trim(string s, int n) => s.Length <= n ? s : s[..n];
    }
}

/// <summary>
/// Records telemetry every 2 s for a fixed time while an external workload runs (a QFN benchmark command, or the built-in
/// fp16 GEMM in WSL), then writes CSV + a checkpoint summary. It measures; it never changes power settings except an
/// optional, restored CPU EPP for the EPP A/B experiment.
/// </summary>
public static class SustainedBenchRunner
{
    public static async Task<BenchSummary> RunAsync(string label, double minutes, string? command, bool gemm, uint? epp,
                                                    string outDir, Action<string> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(outDir);
        string stem = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Sanitize(label)}";
        var cfg = Config.AppConfig.Load();
        var mode = cfg.Find(cfg.CurrentMode);
        var support = SustainedProviderRegistry.BuiltIn.Resolve(PlatformIdentity.Read());
        uint? eppE = null, eppP = null;
        if (epp is uint e) { eppE = Power.PowerControl.GetEpp(true); eppP = Power.PowerControl.GetEpp(true, true); Power.PowerControl.SetEpp(true, e, false); Power.PowerControl.SetEpp(true, e, true); }
        Process? work = null, py = null;
        WorkloadLog? log = null;
        var tflops = new List<(DateTime, double)>();
        var samples = new List<SustainedSample>();
        using var rec = new SustainedRecorder(outDir, stem);
        using var hub = new SensorHub(cpuPower: true);
        try
        {
            if (gemm) py = StartGemm(minutes, tflops, progress);
            if (command is not null)
            {
                // cmd.exe from System32 by full path: a bare name is looked up in the application folder first.
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c " + command)
                { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                var workLog = log = new WorkloadLog(Path.Combine(outDir, $"workload-{stem}.log"));
                work = Process.Start(psi)!;
                work.OutputDataReceived += (_, a) => workLog.Write(a.Data);
                work.ErrorDataReceived += (_, a) => workLog.Write(a.Data);
                work.BeginOutputReadLine(); work.BeginErrorReadLine();
            }
            var start = DateTime.Now;
            progress($"recording {minutes:0.#} min → {rec.CsvPath}");
            while (DateTime.Now - start < TimeSpan.FromMinutes(minutes) && !ct.IsCancellationRequested)
            {
                await Task.Delay(2000, CancellationToken.None);
                var s = SustainedSample.From(hub.Sample(), support.Provider) with { GpuCoreMv = Tuning.UndervoltProbe.ReadCoreMv() };
                samples.Add(s);
                rec.Write(s);
                if (samples.Count % 30 == 0) progress($"{(DateTime.Now - start).TotalMinutes:0.0} min: GPU {s.GpuW:0.0} W {s.GpuMhz} MHz, SoC {s.SocTempC:0} °C, reasons {ClockEvents.Describe(s.Reasons)}");
                if (command is not null && work!.HasExited && !gemm) { progress("workload exited"); break; }
            }
            var summary = new BenchSummary(label, start, Math.Round((DateTime.Now - start).TotalMinutes, 2), command, gemm ? "fp16 GEMM 8192³ (WSL)" : null, epp,
                cfg.Suspended ? "Windows defaults" : cfg.CurrentMode, SustainedDiagnostics.ConfiguredThermalPreset(mode),
                BenchSummary.ComputeCheckpoints(samples, start, tflops), BenchSummary.ClassShares(samples, support), rec.CsvPath);
            File.WriteAllText(Path.Combine(outDir, $"summary-{stem}.json"), summary.ToJson());
            return summary;
        }
        finally
        {
            try { if (py is { HasExited: false }) py.Kill(true); } catch { }
            try { if (work is { HasExited: false }) work.Kill(true); } catch { }
            // The output handlers can still be draining after the workload exits: give them a moment, then close the
            // log. A line that arrives later is dropped instead of written to a disposed writer.
            try { work?.WaitForExit(TimeSpan.FromSeconds(5)); } catch { }
            log?.Dispose();
            work?.Dispose();
            if (eppE is uint re) Power.PowerControl.SetEpp(true, re, false);
            if (eppP is uint rp) Power.PowerControl.SetEpp(true, rp, true);
        }
    }

    static Process? StartGemm(double minutes, List<(DateTime, double)> tflops, Action<string> progress)
    {
        string? script = Diagnostics.PerfTest.FindGpuScript();
        if (script is null) { progress("tools/gpu_load.py not found: GEMM skipped"); return null; }
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wsl.exe")) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-d", Diagnostics.PerfTest.WslDistro, "--cd", "/tmp", "--", Diagnostics.PerfTest.WslPython, "-", ((int)(minutes * 60) + 30).ToString(CultureInfo.InvariantCulture) })
            psi.ArgumentList.Add(a);
        var py = Process.Start(psi)!;
        py.StandardInput.Write(File.ReadAllText(script));
        py.StandardInput.Close();
        py.OutputDataReceived += (_, e) =>
        {
            if (e.Data?.StartsWith("TFLOPS ") == true && double.TryParse(e.Data[7..], NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
                lock (tflops) tflops.Add((DateTime.Now, t));
        };
        py.ErrorDataReceived += (_, _) => { };
        py.BeginOutputReadLine(); py.BeginErrorReadLine();
        return py;
    }

    static string Sanitize(string s) => new(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray());

    /// <summary>
    /// The workload's output file. Lines arrive on thread-pool threads, possibly after the process has exited, so
    /// writes and closing share a lock and a write after closing is ignored instead of throwing.
    /// </summary>
    internal sealed class WorkloadLog(string path) : IDisposable
    {
        readonly StreamWriter _writer = new(path) { AutoFlush = true };
        bool _closed;

        public void Write(string? line)
        {
            if (line is null) return;
            lock (_writer) { if (!_closed) _writer.WriteLine(line); }
        }

        public void Dispose()
        {
            lock (_writer)
            {
                if (_closed) return;
                _closed = true;
                _writer.Dispose();
            }
        }
    }
}
