using System.Diagnostics;
using System.Globalization;
using SparkHelper.Core.Config;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Diagnostics;

public sealed record PerfResult(
    string Mode, string Phase, bool OnAc, bool EnergySaver,
    double? CpuMops, double? GpuTflops, double? GpuW, double? GpuMHz, double? CpuMHz, double? CpuUtil,
    double? MaxSocC, double? SystemW, string ClockLimits);

/// <summary>
/// Compares modes by *throughput* under CPU-only, GPU-only and combined load, so the effect of
/// Windows power mode / boost policy on the firmware power budget is measured, not guessed.
/// GPU load runs tools/gpu_load.py in WSL (CUDA PyTorch venv at /opt/bench by default).
/// </summary>
public static class PerfTest
{
    public static string WslPython { get; set; } = "/opt/bench/bin/python";
    public static string WslDistro { get; set; } = "Ubuntu";

    public static string? FindGpuScript()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, "tools", "gpu_load.py");
            if (File.Exists(p)) return p;
        }
        var cwd = Path.Combine(Environment.CurrentDirectory, "tools", "gpu_load.py");
        return File.Exists(cwd) ? cwd : null;
    }

    /// <summary>SoC temperature every phase must start below.</summary>
    public static double CoolToC { get; set; } = 60;

    static async Task<double?> CoolDownAsync(SensorHub hub, double targetC, TimeSpan max, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        double? t = hub.Sample().MaxThermalC;
        while (t > targetC && sw.Elapsed < max)
        {
            await Task.Delay(2000, ct);
            t = hub.Sample().MaxThermalC;
        }
        await Task.Delay(2000, ct);
        return t;
    }

    /// <summary>Phases to run: any of "cpu", "gpu", "cpu+gpu". Null = all available.</summary>
    public static HashSet<string>? PhaseFilter { get; set; }

    public static async Task<List<PerfResult>> RunAsync(AppConfig cfg, IEnumerable<string> modes, int seconds,
        bool gpu, Action<string>? progress = null, CancellationToken ct = default)
    {
        string? script = gpu ? FindGpuScript() : null;
        if (gpu && script is null) progress?.Invoke("tools/gpu_load.py not found - GPU phases skipped");
        string previous = cfg.CurrentMode;
        var results = new List<PerfResult>();
        using var hub = new SensorHub();
        try
        {
            foreach (var name in modes)
            {
                // "current" measures the system as it is right now (e.g. after manual caps) without applying a mode.
                bool keep = name.Equals("current", StringComparison.OrdinalIgnoreCase);
                var mode = keep ? new ModeProfile { Name = "current" } : cfg.Find(name) ?? throw new ArgumentException($"No mode named '{name}'.");
                if (!keep)
                {
                    foreach (var line in await ModeManager.ApplyAsync(cfg, mode, remember: false))
                        if (!line.EndsWith("OK")) progress?.Invoke($"  {line}");
                    await Task.Delay(5000, ct);
                }

                var phases = new List<(string Name, bool Cpu, bool Gpu)> { ("cpu", true, false) };
                if (script != null) { phases.Add(("gpu", false, true)); phases.Add(("cpu+gpu", true, true)); }
                if (PhaseFilter is { Count: > 0 } pf) phases = phases.Where(p => pf.Contains(p.Name)).ToList();
                foreach (var ph in phases)
                {
                    // Every phase starts from the same temperature, otherwise later phases run on a heat-soaked SoC
                    // and look slower (measured: 98 C after 10 s of GPU load).
                    double? t = await CoolDownAsync(hub, CoolToC, TimeSpan.FromSeconds(180), ct);
                    progress?.Invoke($"{mode.Name} / {ph.Name}: {seconds}s (start {t:0} C)");
                    results.Add(await RunPhaseAsync(hub, mode.Name, ph.Name, ph.Cpu, ph.Gpu ? script : null, seconds, ct));
                }
            }
        }
        finally
        {
            if (modes.Any(m => !m.Equals("current", StringComparison.OrdinalIgnoreCase)) && cfg.Find(previous) is { } prev)
            {
                await ModeManager.ApplyAsync(cfg, prev, remember: false);
                progress?.Invoke($"Restored mode: {previous}");
            }
        }
        return results;
    }

    static async Task<PerfResult> RunPhaseAsync(SensorHub hub, string mode, string phase, bool cpu, string? gpuScript, int seconds, CancellationToken ct)
    {
        using var stress = new CpuStress();
        Process? py = null;
        var tflops = new List<double>();
        if (gpuScript != null)
        {
            // The script is piped over stdin ("python -") instead of passed as /mnt/c/... path: WSL does not see every
            // Windows folder (e.g. it could not see %LOCALAPPDATA%\shb from an elevated run), and paths may contain spaces.
            // System32 by full path: perftest switches modes and can run elevated, and a bare name is looked up in the
            // application folder first.
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wsl.exe"))
            {
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var a in new[] { "-d", WslDistro, "--cd", "/tmp", "--", WslPython, "-", (seconds + 8).ToString(CultureInfo.InvariantCulture) })
                psi.ArgumentList.Add(a);
            py = Process.Start(psi)!;
            await py.StandardInput.WriteAsync(await File.ReadAllTextAsync(gpuScript, ct));
            py.StandardInput.Close();
            var ready = new TaskCompletionSource();
            py.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                if (e.Data.StartsWith("READY")) ready.TrySetResult();
                else if (e.Data.StartsWith("TFLOPS ") && double.TryParse(e.Data[7..], CultureInfo.InvariantCulture, out var t)) lock (tflops) tflops.Add(t);
            };
            py.ErrorDataReceived += (_, _) => { };
            py.BeginOutputReadLine(); py.BeginErrorReadLine();
            await Task.WhenAny(ready.Task, Task.Delay(60000, ct));   // CUDA init in WSL takes a few seconds
        }
        if (cpu) stress.Start(StressTarget.All);
        await Task.Delay(4000, ct);   // ramp
        lock (tflops) tflops.Clear();
        stress.ResetCount();
        var sw = Stopwatch.StartNew();
        var samples = new List<SensorSnapshot>();
        ulong reasons = 0;
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            await Task.Delay(1000, ct);
            var s = hub.Sample();
            samples.Add(s);
            reasons |= s.Gpu?.ClockEventReasons ?? 0;
        }
        long blocks = stress.Blocks;
        double elapsed = sw.Elapsed.TotalSeconds;
        stress.Stop();
        if (py != null) { try { if (!py.WaitForExit(15000)) py.Kill(true); } catch { } }

        double? Avg(Func<SensorSnapshot, double?> f) { var v = samples.Select(f).Where(x => x.HasValue).Select(x => x!.Value).ToList(); return v.Count == 0 ? null : v.Average(); }
        double? gpuT; lock (tflops) gpuT = tflops.Count == 0 ? null : tflops.Average();
        var bat = samples.LastOrDefault()?.Battery;
        return new PerfResult(mode, phase, bat?.AcOnline ?? true, PowerControl.EnergySaverOn,
            cpu ? blocks * 0.2 / elapsed : null,   // 0.2 M iterations per block -> M iterations/s
            gpuT, Avg(s => s.Gpu?.PowerW), Avg(s => s.Gpu?.ClockMHz), Avg(s => s.Cpu.FreqMHz), Avg(s => s.Cpu.UtilPct),
            samples.Select(s => s.MaxThermalC).Max(), Avg(s => s.Battery?.SystemDrawW), ClockEvents.Describe(reasons));
    }
}
