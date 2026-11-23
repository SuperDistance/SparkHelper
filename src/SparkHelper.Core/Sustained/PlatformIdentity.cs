using System.Management;
using System.Runtime.InteropServices;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Sustained;

/// <summary>Who this machine is, read through Windows CIM/WMI (no admin rights needed).</summary>
public sealed record PlatformIdentity(
    string? Manufacturer, string? Model, string? Board, string? BiosVersion,
    string OsVersion, string Architecture, string? NvidiaDriver, bool HpThermalInterface, string? DsdtSha256 = null)
{
    public static PlatformIdentity Read() => new(
        Wmi.First("Win32_ComputerSystem", "Manufacturer"),
        Wmi.First("Win32_ComputerSystem", "Model"),
        Wmi.First("Win32_BaseBoard", "Product"),
        Wmi.First("Win32_BIOS", "SMBIOSBIOSVersion"),
        OsBuild(),
        RuntimeInformation.OSArchitecture.ToString(),
        Nvml.Available ? Nvml.DriverVersion() : null,
        Platform.HpThermalProfile.IsPresent,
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
    /// <summary>Not the HP OmniBook X 14 N1X: read-only, controls unavailable.</summary>
    Unsupported,
    /// <summary>Right model, but a BIOS whose STPS behaviour has not been checked: read-only by default.</summary>
    UnverifiedFirmware,
    /// <summary>Model, board and BIOS whose DSDT/STPS path and decline were checked.</summary>
    Validated,
}

public sealed record Compatibility(CompatibilityLevel Level, string Reason)
{
    public bool ControlAllowed => Level == CompatibilityLevel.Validated;
}

/// <summary>
/// Hardware gate for any firmware write. Only the exact HP OmniBook X 14 (board 8F22) with a BIOS whose
/// <c>\_SB.WMID.STPS</c> handler was read from its DSDT is validated; everything else stays monitor-only.
/// </summary>
public static class HpN1xCompatibility
{
    /// <summary>
    /// Firmware whose DSDT STPS handler (WMI 0x4C write) was read and whose power-policy decline was reproduced on Windows:
    /// BIOS version → SHA-256 of its DSDT. F.06 (2026-10-15): test unit, decline reproduced 2026-11-22 (docs/SUSTAINED.md).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> ValidatedFirmware = new Dictionary<string, string>
    {
        ["F.06"] = "1b7cdbc1c80179f7",   // prefix of the DSDT SHA-256; see DsdtMatches
    };
    /// <summary>Reported by others with the same behaviour (issue #1521: F.02, F.06; spark-dashboard: F.05), not checked here.</summary>
    public static readonly string[] ReportedBios = { "F.02", "F.05" };

    static bool DsdtMatches(string? sha, string expectedPrefix) => sha?.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) == true;

    public static Compatibility Evaluate(PlatformIdentity id)
    {
        bool hp = id.Manufacturer?.Contains("HP", StringComparison.OrdinalIgnoreCase) == true;
        bool model = id.Model?.Contains("OmniBook X", StringComparison.OrdinalIgnoreCase) == true &&
                     id.Model.Contains("14-ks", StringComparison.OrdinalIgnoreCase);
        if (!hp || !model)
            return new(CompatibilityLevel.Unsupported, $"Not an HP OmniBook X 14-ks ({id.Manufacturer} {id.Model}); monitor only.");
        if (!string.Equals(id.Board?.Trim(), "8F22", StringComparison.OrdinalIgnoreCase))
            return new(CompatibilityLevel.Unsupported, $"Board {id.Board ?? "unknown"} is not 8F22; monitor only.");
        if (!id.Architecture.Equals("Arm64", StringComparison.OrdinalIgnoreCase))
            return new(CompatibilityLevel.Unsupported, $"{id.Architecture} OS; the N1X controls need native Windows on Arm.");
        if (!id.HpThermalInterface)
            return new(CompatibilityLevel.Unsupported, "HP BIOS WMI interface (root\\wmi hpqBIntM) not found; monitor only.");
        string bios = NormalizeBios(id.BiosVersion);
        if (ValidatedFirmware.TryGetValue(bios, out var dsdt))
            return DsdtMatches(id.DsdtSha256, dsdt)
                ? new(CompatibilityLevel.Validated, $"HP OmniBook X 14 (8F22), BIOS {bios}, DSDT {id.DsdtSha256![..16]}: STPS path verified.")
                : new(CompatibilityLevel.UnverifiedFirmware, $"BIOS {bios} but a different DSDT ({id.DsdtSha256?[..Math.Min(16, id.DsdtSha256.Length)] ?? "unreadable"}); monitor only.");
        string note = ReportedBios.Contains(bios) ? " (reported to behave the same on Linux, not verified here)" : "";
        return new(CompatibilityLevel.UnverifiedFirmware, $"BIOS {id.BiosVersion ?? "unknown"} not verified{note}; monitor only.");
    }

    /// <summary>"F.05", "F.05 " or "HP F.05 (01/07/2026)" → "F.05".</summary>
    public static string NormalizeBios(string? bios)
    {
        if (string.IsNullOrWhiteSpace(bios)) return "";
        var m = System.Text.RegularExpressions.Regex.Match(bios, @"\b([A-Z])\.(\d{2})\b");
        return m.Success ? $"{m.Groups[1].Value}.{m.Groups[2].Value}" : bios.Trim();
    }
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
