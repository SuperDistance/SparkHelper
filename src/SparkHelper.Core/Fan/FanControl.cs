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
        "No fan curve or RPM is exposed: Windows sees a generic ACPI fan and NVML reports no fan. Available levers: the ACPI " +
        "cooling policy (Active/Passive, per mode) and HP's BIOS 'Fan Always On' setting.";
    public int? ReadRpm() => null;
    public bool ApplyCurve(IReadOnlyList<FanCurvePoint> curve) => false;
}

public static class FanProviders
{
    public static IFanProvider Detect() => new FirmwareFanProvider();
}
