using System.Diagnostics;
using System.Management;
using System.Security.Principal;

namespace SparkHelper.Core.Firmware;

/// <summary>
/// HP's documented BIOS configuration interface (root\HP\InstrumentedBIOS), the same one HP's
/// BIOS Configuration Utility and HP CMSL use. Reading and writing need admin rights.
/// Only whitelisted, reversible settings can be written.
/// </summary>
public static class HpBios
{
    public const string FanAlwaysOn = "Fan Always On";

    static readonly Dictionary<string, string[]> Writable = new(StringComparer.Ordinal)
    {
        [FanAlwaysOn] = new[] { "Enable", "Disable" },
    };

    public static bool IsElevated => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>Current value of an enumeration setting, e.g. "Enable". Requires admin.</summary>
    public static string? Get(string name)
    {
        using var s = new ManagementObjectSearcher(new ManagementScope(@"root\HP\InstrumentedBIOS"),
            new ObjectQuery($"SELECT CurrentValue, Value FROM HP_BIOSEnumeration WHERE Name='{name.Replace("'", "''")}'"));
        foreach (ManagementObject o in s.Get())
            using (o) return o["CurrentValue"]?.ToString() ?? o["Value"]?.ToString()?.Split(',').FirstOrDefault(v => v.StartsWith('*'))?.TrimStart('*');
        return null;
    }

    /// <summary>Writes a whitelisted setting. Returns HP's status code (0 = success, 6 = access denied / BIOS password).</summary>
    public static uint Set(string name, string value)
    {
        if (!Writable.TryGetValue(name, out var allowed) || !allowed.Contains(value))
            throw new ArgumentException($"'{name}' = '{value}' is not an allowed SparkHelper BIOS change.");
        using var cls = new ManagementClass(new ManagementScope(@"root\HP\InstrumentedBIOS"), new ManagementPath("HP_BIOSSettingInterface"), null);
        foreach (ManagementObject iface in cls.GetInstances())
        {
            using (iface)
            {
                using var inParams = iface.GetMethodParameters("SetBIOSSetting");
                inParams["Name"] = name;
                inParams["Value"] = value;
                inParams["Password"] = "";   // no BIOS admin password set; HP returns 6 if one is required
                using var outParams = iface.InvokeMethod("SetBIOSSetting", inParams, null);
                return Convert.ToUInt32(outParams["Return"]);
            }
        }
        throw new InvalidOperationException("HP_BIOSSettingInterface not found.");
    }

    public static string Describe(uint code) => code switch
    {
        0 => "OK", 1 => "not supported", 2 => "unspecified error", 3 => "timeout", 4 => "failed",
        5 => "invalid parameter", 6 => "access denied (BIOS administrator password set?)", _ => $"code {code}",
    };

    /// <summary>
    /// Re-launches <paramref name="exe"/> elevated (UAC prompt) with <paramref name="args"/> plus
    /// "--result &lt;file&gt;", waits, and returns what the elevated instance wrote to that file.
    /// </summary>
    public static string RunElevated(string exe, IEnumerable<string> args)
    {
        string result = Path.Combine(Path.GetTempPath(), $"sparkhelper-{Guid.NewGuid():N}.txt");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        psi.Arguments = string.Join(" ", args.Concat(new[] { "--result", result }).Select(Quote));
        try
        {
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            return File.Exists(result) ? File.ReadAllText(result).Trim() : $"elevated run exited with code {p.ExitCode}";
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { return "cancelled at the UAC prompt"; }
        finally { try { File.Delete(result); } catch { } }
    }

    static string Quote(string a) => a.Contains(' ') ? $"\"{a}\"" : a;
}
