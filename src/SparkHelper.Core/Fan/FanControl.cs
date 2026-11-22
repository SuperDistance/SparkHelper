namespace SparkHelper.Core.Fan;

public sealed record FanCurvePoint(int TempC, int Percent);

/// <summary>
/// Fan control is a provider so an OEM backend can be added without touching the UI
/// (G-Helper's equivalent is AsusACPI's fan curve calls). Providers must report honestly
/// when the firmware does not expose control.
/// </summary>
public interface IFanProvider
{
    string Name { get; }
    bool CanRead { get; }
    bool CanWriteCurve { get; }
    string Status { get; }
    int? ReadRpm();
    bool ApplyCurve(IReadOnlyList<FanCurvePoint> curve);
}

/// <summary>Default on the HP OmniBook X 14 (N1X): fan curve lives in the EC, nothing exposed to Windows.</summary>
public sealed class FirmwareFanProvider : IFanProvider
{
    public string Name => "Firmware (EC) managed";
    public bool CanRead => false;
    public bool CanWriteCurve => false;
    public string Status =>
        "Not exposed: Windows sees only a generic ACPI fan, NVML reports no fan, and HP's BIOS WMI needs admin " +
        "and has no documented fan commands. The NVIDIA app has NvOc Get/SetFanSettings internally (see docs/RESEARCH.md).";
    public int? ReadRpm() => null;
    public bool ApplyCurve(IReadOnlyList<FanCurvePoint> curve) => false;
}

public static class FanProviders
{
    public static IFanProvider Detect() => new FirmwareFanProvider();
}
