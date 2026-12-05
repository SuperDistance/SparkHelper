using System.Globalization;

namespace SparkHelper.Core.Sensors;

/// <summary>The power readings the hover ball shows, worked out from one sensor snapshot (testable).</summary>
/// <remarks>
/// CPU W is the CPU cores only and GPU W is the GPU rail from NVML. Neither covers the memory, the SoC fabric, the screen,
/// the SSD, Wi-Fi or conversion losses, so on battery the gauge's whole-laptop draw is well above CPU+GPU+NPU
/// (about 9 W more at idle, about 33 W more while Basalt decodes, when the memory streams the weights).
/// </remarks>
public sealed record BallReadings(double? TotalW, string TotalLabel, double? CpuW, double? GpuW, double? TempC)
{
    public double? NpuW { get; init; }

    /// <summary>CPU cores + GPU + NPU: the parts of the laptop that have their own power sensor.</summary>
    public double? MeteredW => CpuW is double c && GpuW is double g ? c + g + (NpuW ?? 0) : null;

    /// <summary>On battery, what the gauge measures beyond the metered parts: memory, fabric, screen, SSD, Wi-Fi, losses.</summary>
    public double? UnmeteredW => TotalLabel == "total" && TotalW is double t && MeteredW is double m ? Math.Max(0, t - m) : null;

    public static BallReadings From(SensorSnapshot s)
    {
        double? cpu = s.Cpu.Power?.Watts, gpu = s.Gpu?.PowerW, npu = s.Npu?.PowerW;
        // On battery the fuel gauge measures the whole laptop. On AC nothing does, so show the metered parts and say so.
        if (s.Battery?.SystemDrawW is double sys)
            return new(sys, "total", cpu, gpu, s.MaxThermalC) { NpuW = npu };
        var r = new BallReadings(null, "cpu+gpu", cpu, gpu, s.MaxThermalC) { NpuW = npu };
        return r with { TotalW = r.MeteredW };
    }

    /// <summary>Tooltip lines for the power readings.</summary>
    public string Describe() => TotalLabel == "total"
        ? $"System {Format(TotalW)} W (battery gauge, whole laptop)" +
          $"\nMetered {Format(MeteredW)} W: CPU cores {Format(CpuW)} · GPU {Format(GpuW)} · NPU {Format(NpuW)}" +
          $"\nNot metered {Format(UnmeteredW)} W: memory, SoC fabric, screen, SSD, Wi-Fi, losses"
        : $"CPU+GPU+NPU {Format(TotalW)} W: CPU cores {Format(CpuW)} · GPU {Format(GpuW)} · NPU {Format(NpuW)}" +
          "\nOn AC nothing measures the memory, screen and the rest of the laptop";

    /// <summary>"8.4" below 10 W, "42" above; "–" when unknown.</summary>
    public static string Format(double? w) =>
        w is double v ? v.ToString(v < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) : "–";
}
