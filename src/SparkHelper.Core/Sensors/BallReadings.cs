using System.Globalization;

namespace SparkHelper.Core.Sensors;

/// <summary>The three power readings the hover ball shows, worked out from one sensor snapshot (testable).</summary>
public sealed record BallReadings(double? TotalW, string TotalLabel, double? CpuW, double? GpuW, double? TempC)
{
    public static BallReadings From(SensorSnapshot s)
    {
        double? cpu = s.Cpu.Power?.Watts, gpu = s.Gpu?.PowerW, npu = s.Npu?.PowerW;
        // On battery the fuel gauge measures the whole laptop. On AC nothing does, so add up what the SoC reports.
        if (s.Battery?.SystemDrawW is double sys)
            return new(sys, "total", cpu, gpu, s.MaxThermalC);
        double? soc = cpu is double c && gpu is double g ? c + g + (npu ?? 0) : null;
        return new(soc, "soc", cpu, gpu, s.MaxThermalC);
    }

    /// <summary>"8.4" below 10 W, "42" above; "–" when unknown.</summary>
    public static string Format(double? w) =>
        w is double v ? v.ToString(v < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) : "–";
}
