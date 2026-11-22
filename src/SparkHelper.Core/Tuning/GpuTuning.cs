using SparkHelper.Core.Native;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Tuning;

public sealed record GpuTuningCaps(bool PowerLimit, bool VfOffset, bool ClockLock, uint MinMHz, uint MaxMHz, NvApiPstates? Pstates)
{
    /// <summary>Clock offsets (OC / curve undervolt) become usable only when a driver opens a non-zero range.</summary>
    public bool OffsetsUnlocked => VfOffset || Pstates?.AnyOffsetAllowed == true;
    public bool VoltageControl => Pstates?.VoltageDomains > 0;
}

/// <summary>
/// GPU tuning through NVML only (vendor-neutral across RTX Spark laptops).
/// On N1X the driver rejects power-limit and voltage/frequency-offset calls (NVML_ERROR_NOT_SUPPORTED), so the
/// supported lever is a locked clock range: capping the top clock keeps the GPU on a lower voltage point
/// (an undervolt-like efficiency gain) and lowers its power. Requires admin; resets on reboot / driver reload.
/// </summary>
public static class GpuTuning
{
    public const int NvmlNoPermission = 4;

    public static GpuTuningCaps Capabilities()
    {
        if (Nvml.GpuHandle() is not IntPtr h) return new(false, false, false, 0, 0, null);
        bool pl = NvmlApi.nvmlDeviceGetPowerManagementLimitConstraints(h, out _, out _) == 0;
        bool vf = NvmlApi.nvmlDeviceGetGpcClkMinMaxVfOffset(h, out int vmin, out int vmax) == 0 && (vmin != 0 || vmax != 0);
        uint min = 0, max = 0;
        bool range = NvmlApi.nvmlDeviceGetMinMaxClockOfPState(h, 0, 0, out min, out max) == 0;
        return new(pl, vf, range, min, max, NvApi.ReadPstates());
    }

    /// <summary>Locks graphics clocks to [min, max] MHz. Returns the NVML status (0 = OK, 4 = needs admin).</summary>
    public static int LockClocks(uint minMHz, uint maxMHz)
    {
        if (Nvml.GpuHandle() is not IntPtr h) return -1;
        var caps = Capabilities();
        if (caps.MaxMHz > 0) { maxMHz = Math.Clamp(maxMHz, caps.MinMHz, caps.MaxMHz); minMHz = Math.Clamp(minMHz, caps.MinMHz, maxMHz); }
        return NvmlApi.nvmlDeviceSetGpuLockedClocks(h, minMHz, maxMHz);
    }

    public static int ResetClocks() => Nvml.GpuHandle() is IntPtr h ? NvmlApi.nvmlDeviceResetGpuLockedClocks(h) : -1;

    public static string Describe(int rc) => rc switch
    {
        0 => "OK", 3 => "not supported by this GPU/driver", 4 => "needs administrator rights", -1 => "no NVIDIA GPU", _ => $"NVML error {rc}",
    };
}
