using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Sustained;

/// <summary>
/// One telemetry sample for the sustained-performance feature. Every field is a real reading or null ("unavailable");
/// nothing is estimated from another quantity. In particular the SoC power limits (PL1/PL2) are not exposed to Windows
/// on the HP OmniBook X N1X (only firmware's FFA0 _DSM reads them), so they stay null and are reported as unavailable.
/// </summary>
public sealed record SustainedSample(
    DateTime Time, bool? OnAc,
    double? GpuW, uint? GpuMhz, uint? GpuUtil, uint? GpuTempC, int? PState, ulong? Reasons,
    double? CpuW, double? NpuW, double? SocTempC, string? SocTempSource)
{
    /// <summary>GPU core voltage, mV (NVAPI ClientVoltRailsGetStatus, read-only).</summary>
    public double? GpuCoreMv { get; init; }

    /// <summary>Battery pack temperature (HP WMI via the elevated helper; may be up to a few minutes old).</summary>
    public double? BatteryTempC { get; init; }
    public DateTime? BatteryTempAt { get; init; }

    /// <summary>Measured CPU + GPU + NPU power (the parts with meters), not the SoC power limit.</summary>
    public double? MeasuredSocW => CpuW is double c && GpuW is double g ? c + g + (NpuW ?? 0) : null;
    public double? Pl1W => null;
    public double? Pl2W => null;
    public double? FanRpm => null;
    public bool Busy => GpuUtil is >= 70;
    public bool HasReason(ulong bit) => Reasons is ulong r && (r & bit) != 0;

    public const string Pl1Unavailable =
        "Not exposed to Windows: the HP firmware keeps PL1/PL2 in an SoC memory block read only by its own ACPI method.";
    public const string FanUnavailable =
        "Not exposed to Windows on this model (no fan tachometer interface for applications).";

    public static SustainedSample From(SensorSnapshot s)
    {
        var g = s.Gpu;
        var (temp, src) = SocTemp(s.ThermalZonesC);
        return new(s.Time, s.Battery?.AcOnline, g?.PowerW, g?.ClockMHz, g?.UtilPct, g?.TempC, g?.PState, g?.ClockEventReasons,
            s.Cpu.Power?.Watts, s.Npu?.PowerW, temp, src);
    }

    /// <summary>
    /// SoC temperature: the HP DSDT thermal zone TSOC (fed by the firmware's PTJK SoC junction temperature) when present,
    /// otherwise the hottest ACPI thermal zone.
    /// </summary>
    public static (double? C, string? Source) SocTemp(IReadOnlyDictionary<string, double> zones)
    {
        foreach (var (k, v) in zones) if (k.Contains("TSOC", StringComparison.OrdinalIgnoreCase)) return Plausible(v, k);
        return zones.Count == 0 ? (null, null) : Plausible(zones.Values.Max(), "max ACPI thermal zone");
    }

    /// <summary>Implausible readings (sensor faults, unit errors) are treated as missing, never as a real value.</summary>
    static (double?, string?) Plausible(double c, string src) => c is > 5 and < 125 ? (c, src) : (null, null);
}
