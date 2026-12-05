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

    public string? ProviderId { get; init; }

    /// <summary>Battery pack temperature (HP WMI via the elevated helper; may be up to a few minutes old).</summary>
    public double? BatteryTempC { get; init; }
    public DateTime? BatteryTempAt { get; init; }

    /// <summary>Power flowing into the battery, W (Windows battery status); 0 when not charging.</summary>
    public double? BatteryChargeW { get; init; }
    /// <summary>Power drawn from the battery, W (Windows battery status); on AC this means the charger is maxed out.</summary>
    public double? BatteryDischargeW { get; init; }
    /// <summary>Remaining battery capacity, mWh (Windows battery status).</summary>
    public double? BatteryMwh { get; init; }

    /// <summary>Measured CPU cores + GPU + NPU power (the parts with meters), not the SoC power limit. It leaves out the
    /// memory, fabric, screen and the rest of the laptop; the name is kept for the CSV/JSON field.</summary>
    public double? MeasuredSocW => CpuW is double c && GpuW is double g ? c + g + (NpuW ?? 0) : null;
    public double? Pl1W => null;
    public double? Pl2W => null;
    public double? FanRpm => null;
    public bool Busy => GpuUtil is >= 70;
    public bool HasReason(ulong bit) => Reasons is ulong r && (r & bit) != 0;

    public const string Pl1Unavailable =
        "No Windows power-limit sensor is available to SparkHelper.";
    public const string FanUnavailable =
        "No fan tachometer reading is available to SparkHelper.";

    public static SustainedSample From(SensorSnapshot s, ISustainedProvider? provider = null)
    {
        var g = s.Gpu;
        var (temp, src) = provider is null ? HottestZone(s.ThermalZonesC) : provider.SocTemperature(s.ThermalZonesC);
        return new(s.Time, s.Battery?.AcOnline, g?.PowerW, g?.ClockMHz, g?.UtilPct, g?.TempC, g?.PState, g?.ClockEventReasons,
            s.Cpu.Power?.Watts, s.Npu?.PowerW, temp, src) { ProviderId = provider?.Id };
    }

    internal static (double? C, string? Source) HottestZone(IReadOnlyDictionary<string, double> zones) =>
        zones.Count == 0 ? (null, null) : Plausible(zones.Values.Max(), "max ACPI thermal zone");

    /// <summary>Implausible readings (sensor faults, unit errors) are treated as missing, never as a real value.</summary>
    internal static (double?, string?) Plausible(double c, string src) => c is > 5 and < 125 ? (c, src) : (null, null);
}
