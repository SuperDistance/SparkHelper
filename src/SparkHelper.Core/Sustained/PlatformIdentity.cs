using System.Management;
using System.Runtime.InteropServices;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Sustained;

/// <summary>
/// Who this machine is, read through Windows CIM/WMI (no admin rights needed). Vendor-neutral: a provider that depends
/// on a firmware interface registers a presence check in <see cref="Platform.FirmwareInterfaces"/> and tests it with
/// <see cref="Has"/>, so tests can describe any laptop without touching hardware.
/// </summary>
public sealed record PlatformIdentity(
    string? Manufacturer, string? Model, string? Board, string? BiosVersion,
    string OsVersion, string Architecture, string? NvidiaDriver, IReadOnlySet<string> Interfaces, string? DsdtSha256 = null)
{
    static readonly object Gate = new();
    static volatile PlatformIdentity? _known;
    static PlatformIdentity? _partial;
    static DateTime _partialAt;

    /// <summary>
    /// Read once per process: model, board and firmware interfaces do not change while Windows runs. A reading without
    /// maker, model or board is not kept (WMI can fail right after logon, and a tray app that cached that would treat
    /// the validated laptop as an unknown one until it restarts): it is read again after 5 s.
    /// </summary>
    public static PlatformIdentity Current
    {
        get
        {
            if (_known is { } known) return known;
            lock (Gate)
            {
                if (_known is { } again) return again;
                if (_partial is { } partial && DateTime.UtcNow - _partialAt < TimeSpan.FromSeconds(5)) return partial;
                PlatformIdentity read;
                try { read = Read(); }
                catch (Exception) { read = Unknown; }
                if (read.Identified) return _known = read;
                (_partial, _partialAt) = (read, DateTime.UtcNow);
                return read;
            }
        }
    }

    /// <summary>Maker, model and board are all known. Without them no provider validates the laptop and no opt-in can be tied to it.</summary>
    public bool Identified =>
        !string.IsNullOrWhiteSpace(Manufacturer) && !string.IsNullOrWhiteSpace(Model) && !string.IsNullOrWhiteSpace(Board);

    /// <summary>Nothing known. Every provider treats it as a laptop it does not support.</summary>
    public static PlatformIdentity Unknown { get; } = new(null, null, null, null, "", "", null, Platform.FirmwareInterfaces.None);

    /// <summary>True when the firmware interface with this ID (see <see cref="Platform.FirmwareInterfaces"/>) is present.</summary>
    public bool Has(string firmwareInterface) => Interfaces.Contains(firmwareInterface);

    /// <summary>"HP HP OmniBook X Laptop 14-ks000 (board 8F22)".</summary>
    public string Describe() => $"{Manufacturer ?? "unknown maker"} {Model ?? "unknown model"} (board {Board ?? "unknown"})";

    public static PlatformIdentity Read() => new(
        Wmi.First("Win32_ComputerSystem", "Manufacturer"),
        Wmi.First("Win32_ComputerSystem", "Model"),
        Wmi.First("Win32_BaseBoard", "Product"),
        Wmi.First("Win32_BIOS", "SMBIOSBIOSVersion"),
        OsBuild(),
        RuntimeInformation.OSArchitecture.ToString(),
        Nvml.Available ? Nvml.DriverVersion() : null,
        Platform.FirmwareInterfaces.Detect(),
        DsdtHash());

    /// <summary>
    /// SHA-256 of the firmware's DSDT as Windows loaded it (HKLM\HARDWARE\ACPI\DSDT, readable without admin rights):
    /// identifies the exact ACPI code, including the \_SB.WMID.STPS handler a re-send runs.
    /// </summary>
    static string? DsdtHash()
    {
        try
        {
            using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\ACPI\DSDT");
            foreach (var oem in root?.GetSubKeyNames() ?? [])
                using (var k1 = root!.OpenSubKey(oem))
                    foreach (var table in k1?.GetSubKeyNames() ?? [])
                        using (var k2 = k1!.OpenSubKey(table))
                            foreach (var rev in k2?.GetSubKeyNames() ?? [])
                                using (var k3 = k2!.OpenSubKey(rev))
                                    if (k3?.GetValue("00000000") is byte[] aml)
                                        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(aml)).ToLowerInvariant();
        }
        catch { }
        return null;
    }

    static string OsBuild()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string? name = k?.GetValue("ProductName") as string, build = k?.GetValue("CurrentBuild") as string;
            object? ubr = k?.GetValue("UBR");
            // ProductName still says "Windows 10" on Windows 11; the build number tells them apart.
            if (build is not null && int.TryParse(build, out int b) && b >= 22000 && name?.StartsWith("Windows 10") == true) name = "Windows 11" + name[10..];
            return $"{name ?? "Windows"} build {build}{(ubr is int u ? $".{u}" : "")}";
        }
        catch { return Environment.OSVersion.VersionString; }
    }
}

public enum CompatibilityLevel
{
    /// <summary>Not a laptop this provider knows: read-only, controls unavailable.</summary>
    Unsupported,
    /// <summary>The right model, but firmware whose behaviour the provider has not checked: read-only.</summary>
    UnverifiedFirmware,
    /// <summary>Model, board and firmware on which the provider's write path and its effect were checked.</summary>
    Validated,
}

public sealed record Compatibility(CompatibilityLevel Level, string Reason)
{
    public bool ControlAllowed => Level == CompatibilityLevel.Validated;
}

/// <summary>Small CIM helpers; every failure reads as "unavailable".</summary>
internal static class Wmi
{
    public static string? First(string cls, string prop, string? where = null, string ns = @"root\cimv2")
    {
        foreach (var row in Rows(cls, new[] { prop }, where, ns)) return row[prop]?.ToString()?.Trim();
        return null;
    }

    public static List<Dictionary<string, object?>> Rows(string cls, string[] props, string? where = null, string ns = @"root\cimv2")
    {
        var list = new List<Dictionary<string, object?>>();
        try
        {
            using var s = new ManagementObjectSearcher(ns, $"SELECT {string.Join(",", props)} FROM {cls}{(where is null ? "" : " WHERE " + where)}");
            using var results = s.Get();
            foreach (ManagementObject o in results)
                using (o) list.Add(props.ToDictionary(p => p, p => { try { return o[p]; } catch { return null; } }));
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or COMException) { }
        return list;
    }
}
