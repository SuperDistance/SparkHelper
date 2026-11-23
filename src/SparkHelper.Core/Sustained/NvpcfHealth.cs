namespace SparkHelper.Core.Sustained;

/// <summary>Raw PnP / driver facts about NVIDIA Platform Controllers and Framework (ACPI\NVDA0820).</summary>
public sealed record NvpcfFacts(
    bool DevicePresent, string? DeviceStatus, uint? ProblemCode, string? DriverVersion, string? DriverDate,
    bool? DriverSigned, string? ServiceState, string? ServiceStartMode);

public enum NvpcfState { NotPresent, Healthy, DriverStopped, DeviceProblem, Unknown }

public sealed record NvpcfHealth(NvpcfState State, string Summary, NvpcfFacts Facts)
{
    /// <summary>Reads the device, its signed driver and the nvpcf kernel service through CIM (no admin rights).</summary>
    public static NvpcfHealth Read() => Evaluate(ReadFacts());

    public static NvpcfFacts ReadFacts()
    {
        var dev = Wmi.Rows("Win32_PnPEntity", new[] { "Status", "ConfigManagerErrorCode", "DeviceID" },
                           "DeviceID LIKE 'ACPI\\\\NVDA0820%'").FirstOrDefault();
        var drv = Wmi.Rows("Win32_PnPSignedDriver", new[] { "DriverVersion", "DriverDate", "IsSigned", "DeviceID" },
                           "DeviceID LIKE 'ACPI\\\\NVDA0820%'").FirstOrDefault();
        var svc = Wmi.Rows("Win32_SystemDriver", new[] { "State", "StartMode" }, "Name='nvpcf'").FirstOrDefault();
        string? date = drv?["DriverDate"] is string d && d.Length >= 8 ? $"{d[..4]}-{d[4..6]}-{d[6..8]}" : null;
        return new(dev is not null, dev?["Status"]?.ToString(), dev?["ConfigManagerErrorCode"] is uint p ? p : null,
            drv?["DriverVersion"]?.ToString(), date, drv?["IsSigned"] as bool?, svc?["State"]?.ToString(), svc?["StartMode"]?.ToString());
    }

    /// <summary>
    /// Health from the facts. NVPCF on Windows coordinates the SoC power budget between CPU and GPU with the platform
    /// firmware; SparkHelper only reports its state and never stops or replaces it.
    /// </summary>
    public static NvpcfHealth Evaluate(NvpcfFacts f)
    {
        if (!f.DevicePresent)
            return new(NvpcfState.NotPresent, "NVIDIA Platform Controllers and Framework device (ACPI\\NVDA0820) not found.", f);
        if (f.ProblemCode is uint p && p != 0)
            return new(NvpcfState.DeviceProblem, $"NVPCF device reports problem code {p} (Device Manager). Reinstall the NVIDIA driver.", f);
        if (f.ServiceState is { } s && !s.Equals("Running", StringComparison.OrdinalIgnoreCase))
            return new(NvpcfState.DriverStopped, $"nvpcf driver is {s} (start mode {f.ServiceStartMode}).", f);
        if (f.DeviceStatus?.Equals("OK", StringComparison.OrdinalIgnoreCase) == true && f.ServiceState is not null)
            return new(NvpcfState.Healthy, $"Running, driver {f.DriverVersion ?? "?"} ({f.DriverDate ?? "?"}){(f.DriverSigned == false ? ", UNSIGNED" : "")}.", f);
        return new(NvpcfState.Unknown, $"Device status {f.DeviceStatus ?? "unknown"}, service {f.ServiceState ?? "unknown"}.", f);
    }
}
