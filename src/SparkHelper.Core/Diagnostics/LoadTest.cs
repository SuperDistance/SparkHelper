using System.Globalization;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Diagnostics;

[Flags]
public enum LoadKind
{
    Idle = 0, Cpu = 1, Gpu = 2, Both = Cpu | Gpu,
    /// <summary>The GPU copying large buffers: limited by memory traffic, like text generation with a local model.</summary>
    GpuMemory = 4,
}

/// <summary>
/// The built-in load test (`spark load`, Sustained performance › Load test): all CPU cores busy, the GPU busy, or
/// both, for a fixed time, to see what cooling, power limits and tuning do under a load that is the same every time.
/// </summary>
public static class LoadTest
{
    public const int MinSeconds = 5, MaxSeconds = 3600, DefaultSeconds = 60;
    /// <summary>Seconds left out of the averages while clocks and power ramp up.</summary>
    public const int RampSeconds = 4;
    /// <summary>The battery's discharge rate follows a change in load about this many seconds late.</summary>
    public const int GaugeLagSeconds = 14;

    public static LoadKind? Parse(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "cpu" => LoadKind.Cpu,
        "gpu" => LoadKind.Gpu,
        "both" or "all" or "cpu+gpu" or "gpu+cpu" => LoadKind.Both,
        "gpumem" or "gpu-mem" or "gpu-memory" or "memory" or "mem" => LoadKind.GpuMemory,
        "idle" or "none" => LoadKind.Idle,   // no load: the same readings as a baseline
        _ => null,
    };

    /// <summary>The word `spark load` takes for this kind.</summary>
    public static string Word(LoadKind kind) => kind switch
    {
        LoadKind.Idle => "idle", LoadKind.Cpu => "cpu", LoadKind.Gpu => "gpu", LoadKind.GpuMemory => "gpumem", _ => "both",
    };

    public static string Name(LoadKind kind) => kind switch
    {
        LoadKind.Idle => "Idle", LoadKind.Cpu => "CPU only", LoadKind.Gpu => "GPU only", LoadKind.GpuMemory => "GPU memory", _ => "CPU + GPU",
    };

    /// <summary>True when the kind puts a load on the GPU.</summary>
    public static bool UsesGpu(LoadKind kind) => kind.HasFlag(LoadKind.Gpu) || kind == LoadKind.GpuMemory;

    public static int ClampSeconds(int seconds) => Math.Clamp(seconds, MinSeconds, MaxSeconds);

    /// <summary>
    /// One line with the averages of a finished run. Throughput is in loop iterations per second of the load itself
    /// (CPU: millions, GPU: billions): comparable between runs on one machine, not between machines. The memory load
    /// reports gigabytes of memory traffic per second instead. System draw skips the first samples of a run that is
    /// long enough, because the battery's rate reading follows the load late (one sample per second is assumed).
    /// </summary>
    public static string Result(LoadKind kind, double seconds, IReadOnlyList<SensorSnapshot> samples, double? cpuMips, double? gpuGips)
    {
        var inv = CultureInfo.InvariantCulture;
        double? Avg(Func<SensorSnapshot, double?> f)
        {
            var v = samples.Select(f).Where(x => x.HasValue).Select(x => x!.Value).ToList();
            return v.Count == 0 ? null : v.Average();
        }
        string F(double? v, string format, string unit) => v is double d ? d.ToString(format, inv) + unit : "n/a";
        var parts = new List<string>
        {
            $"CPU {F(Avg(s => s.Cpu.Power?.Watts), "0.0", " W")}",
            $"GPU {F(Avg(s => s.Gpu?.PowerW), "0.0", " W")} at {F(Avg(s => s.Gpu?.ClockMHz), "0", " MHz")}",
            $"SoC peak {F(samples.Select(s => s.MaxThermalC).Max(), "0", " C")}",
        };
        int late = GaugeLagSeconds - RampSeconds;
        var settled = samples.Count >= late * 2 ? samples.Skip(late).ToList() : samples;
        var draw = settled.Select(s => s.Battery?.SystemDrawW).Where(x => x.HasValue).Select(x => x!.Value).ToList();
        if (draw.Count > 0) parts.Add($"system {draw.Average().ToString("0.0", inv)} W");
        if (cpuMips is double c) parts.Add($"CPU {c.ToString("0", inv)} M it/s");
        if (gpuGips is double g) parts.Add(kind == LoadKind.GpuMemory ? $"GPU memory {g.ToString("0", inv)} GB/s" : $"GPU {g.ToString("0.0", inv)} G it/s");
        return $"{Name(kind)}, {seconds.ToString("0", inv)} s: {string.Join(", ", parts)}";
    }
}
