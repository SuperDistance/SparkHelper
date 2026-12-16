using System.Management;
using SparkHelper.Core.Power;

namespace SparkHelper.Core.Platform;

/// <summary>Firmware thermal profile (fan curve and EC thermal policy) as HP's own software switches it.</summary>
public enum FirmwareThermal
{
    Balanced = 0,
    Performance = 1,
    Cool = 2,
    Quiet = 3,
    /// <summary>HP's adaptive (Smart Sense) mode: the firmware default after boot and hibernate.</summary>
    Adaptive = 5,
}

/// <summary>
/// HP BIOS WMI command 0x4C ("thermal profile") through HP's <c>root\wmi:hpqBIntM</c> interface, the call HP's software
/// (and Linux <c>hp-wmi</c>) uses. On the OmniBook X N1X (BIOS F.05/F.06) the ACPI handler writes the profile to EC register
/// 0x95 over FF-A, and the EC uses it to pick the fan curve and thermal limits.
/// Optional platform extension: it is used only when the interface is present, and reading or writing needs administrator
/// rights (the tuning helper applies it). The rest of SparkHelper stays vendor-neutral.
/// </summary>
public static class HpThermalProfile
{
    /// <summary>ID of HP's BIOS WMI interface in <see cref="FirmwareInterfaces"/> and <see cref="Sustained.PlatformIdentity.Has"/>.</summary>
    public const string InterfaceId = "hp-bios-wmi";
    const string Ns = @"root\wmi";
    const uint Read = 1, Write = 2, ThermalProfile = 0x4C;
    static readonly byte[] Sign = "SECU"u8.ToArray();
    static readonly Lazy<bool> Present = new(Probe);

    /// <summary>The HP BIOS WMI class exists (no admin rights needed; cached).</summary>
    public static bool IsPresent => Present.Value;

    static bool Probe()
    {
        try { using var c = new ManagementClass(Ns, "hpqBIntM", null); c.Get(); return true; }
        catch (ManagementException) { return false; }
        catch (UnauthorizedAccessException) { return true; }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }

    public static string Label(FirmwareThermal? mode) => mode switch
    {
        null or FirmwareThermal.Adaptive => "Adaptive (firmware default)",
        FirmwareThermal.Performance => "Performance (strongest fan)",
        FirmwareThermal.Cool or FirmwareThermal.Quiet => $"{mode} (limits power: GPU ~8 W)",
        _ => mode.Value.ToString(),
    };

    /// <summary>
    /// Cool and Quiet are HP's power-limited tables, not "more cooling": measured on the OmniBook X N1X under a steady CUDA
    /// load, both held the GPU in P8 at ~730-890 MHz and 6-11 W within 2 s (5-17 TFLOPS instead of 60-90).
    /// </summary>
    public static bool LimitsPower(FirmwareThermal? mode) => mode is FirmwareThermal.Cool or FirmwareThermal.Quiet;

    public const string PowerLimitWarning =
        "Cool and Quiet are HP's power-limited fan tables: under load the GPU is held at ~800 MHz / ~8 W (about 1/5 of " +
        "its throughput). For more cooling use Performance.";

    /// <summary>Parses CLI/config words: performance, balanced, cool, quiet, adaptive (or default/auto).</summary>
    public static FirmwareThermal? Parse(string s) => s.Trim().ToLowerInvariant() switch
    {
        "performance" or "perf" => FirmwareThermal.Performance,
        "balanced" => FirmwareThermal.Balanced,
        "cool" => FirmwareThermal.Cool,
        "quiet" => FirmwareThermal.Quiet,
        "adaptive" or "default" or "auto" or "smart" => FirmwareThermal.Adaptive,
        _ => throw new ArgumentException("Choose performance, balanced, cool, quiet or adaptive."),
    };

    /// <summary>Current profile, or null when the firmware does not answer. Needs administrator rights.</summary>
    public static FirmwareThermal? Get()
    {
        var (rc, data) = Call("hpqBIOSInt4", Read, [0, 0, 0, 0]);
        return rc == 0 && data is { Length: > 0 } && Enum.IsDefined(typeof(FirmwareThermal), (int)data[0]) ? (FirmwareThermal)data[0] : null;
    }

    /// <summary>Writes <paramref name="mode"/> unless it is already active; returns a log line. Needs administrator rights.</summary>
    public static string Apply(FirmwareThermal mode) => ApplyWithResult(mode).Message;

    internal static ProfileApplyStep ApplyWithResult(FirmwareThermal mode)
    {
        const string setting = "fanMode";
        try
        {
            if (Get() == mode) return new(setting, ProfileStepStatus.Applied, $"Fan mode {mode}: already active", Unchanged: true);
            var (rc, _) = Call("hpqBIOSInt0", Write, [(byte)mode, 0, 0, 0]);
            if (rc != 0) return new(setting, ProfileStepStatus.Failed, $"Fan mode {mode}: HP BIOS returned {rc}");
            return Get() == mode
                ? new(setting, ProfileStepStatus.Applied, $"Fan mode -> {mode}: OK")
                : new(setting, ProfileStepStatus.Failed, $"Fan mode {mode}: written, read-back differs");
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or InvalidOperationException
                                    or System.Runtime.InteropServices.COMException)
        {
            return new(setting, ProfileStepStatus.Failed, $"Fan mode {mode}: {e.Message.Trim()}");
        }
    }

    /// <summary>
    /// Writes <paramref name="mode"/> even when it is already active. On the OmniBook X N1X the firmware's STPS handler
    /// runs its EC sequence (0x95, value, 0x0E) on every 0x4C write, which restarts the SoC power-limit budget after the
    /// platform power-policy decline (docs/SUSTAINED.md). Only the sustained-performance controller uses this, through
    /// <see cref="Sustained.ReassertGate"/>. Needs administrator rights.
    /// </summary>
    internal static ProfileApplyStep Reassert(FirmwareThermal mode)
    {
        const string setting = "fanMode";
        try
        {
            var (rc, _) = Call("hpqBIOSInt0", Write, [(byte)mode, 0, 0, 0]);
            if (rc != 0) return new(setting, ProfileStepStatus.Failed, $"Re-send {mode}: HP BIOS returned {rc}");
            return Get() == mode
                ? new(setting, ProfileStepStatus.Applied, $"Re-sent thermal profile {mode}: OK")
                : new(setting, ProfileStepStatus.Failed, $"Re-send {mode}: read-back differs");
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or InvalidOperationException
                                    or System.Runtime.InteropServices.COMException)
        {
            return new(setting, ProfileStepStatus.Failed, $"Re-send {mode}: {e.Message.Trim()}");
        }
    }

    static (uint Rc, byte[]? Data) Call(string method, uint command, byte[] data) => Query(ThermalProfile, method, command, data);

    /// <summary>Any HP BIOS WMI command (Sign "SECU"). Needs administrator rights.</summary>
    internal static (uint Rc, byte[]? Data) Query(uint commandType, string method, uint command, byte[] data)
    {
        using var dataClass = new ManagementClass(Ns, "hpqBDataIn", null);
        using var dataIn = dataClass.CreateInstance();
        dataIn["Sign"] = Sign;
        dataIn["Command"] = command;
        dataIn["CommandType"] = commandType;
        dataIn["Size"] = (uint)data.Length;
        dataIn["hpqBData"] = data;

        using var cls = new ManagementClass(Ns, "hpqBIntM", null);
        using var instances = cls.GetInstances();
        foreach (ManagementObject bios in instances)
        {
            using (bios)
            {
                using var inParams = bios.GetMethodParameters(method);
                inParams["InData"] = dataIn;
                using var result = bios.InvokeMethod(method, inParams, null);
                if (result?["OutData"] is not ManagementBaseObject outData) return (uint.MaxValue, null);
                // hpqBIOSInt0's output class (hpqBDataOut0) has no Data property.
                byte[]? bytes = outData.Properties.Cast<PropertyData>().FirstOrDefault(p => p.Name == "Data")?.Value as byte[];
                return (Convert.ToUInt32(outData["rwReturnCode"]), bytes);
            }
        }
        return (uint.MaxValue, null);
    }
}
