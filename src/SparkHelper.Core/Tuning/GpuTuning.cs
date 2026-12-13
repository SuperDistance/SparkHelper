using SparkHelper.Core.Native;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Tuning;

public sealed record GpuTuningCaps(bool PowerLimit, bool VfOffset, bool ClockLock, uint MinMHz, uint MaxMHz, NvApiPstates? Pstates)
{
    /// <summary>An NVIDIA GPU answers through NVML. Without one there is no clock cap to offer.</summary>
    public bool GpuPresent { get; init; }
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
        return new(pl, vf, range, min, max, NvApi.ReadPstates()) { GpuPresent = true };
    }

    public const int TimedOut = -2;

    /// <summary>
    /// How long one locked-clocks call may take. On battery the idle GPU is power-gated and the first call can block
    /// for tens of seconds while the driver wakes it (measured: nvidia-smi -lgc &gt; 25 s); callers must never hang on it.
    /// </summary>
    public static TimeSpan CallTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Locks graphics clocks to [min, max] MHz. Returns the NVML status (0 = OK, 4 = needs admin, -2 = timed out).</summary>
    public static int LockClocks(uint minMHz, uint maxMHz)
    {
        if (Nvml.GpuHandle() is not IntPtr h) return -1;
        // The driver's own range when it answers. The fallback is the N1X range (208–3003 MHz), for the moments its
        // power-gated GPU does not report one; on another GPU the driver still validates what it is given.
        uint lo = 208, hi = 3003;
        if (NvmlApi.nvmlDeviceGetMinMaxClockOfPState(h, 0, 0, out uint mn, out uint mx) == 0 && mx > 0) { lo = mn; hi = mx; }
        maxMHz = Math.Clamp(maxMHz, lo, hi);
        minMHz = Math.Clamp(minMHz, lo, maxMHz);
        return WithTimeout(() => NvmlApi.nvmlDeviceSetGpuLockedClocks(h, minMHz, maxMHz));
    }

    public static int ResetClocks() => Nvml.GpuHandle() is IntPtr h ? WithTimeout(() => NvmlApi.nvmlDeviceResetGpuLockedClocks(h)) : -1;

    /// <summary>
    /// The last driver call that did not finish within <see cref="CallTimeout"/>; it keeps running and completes when
    /// the GPU wakes (observed: ~1-2 min on battery). Long-lived callers (the tuning helper) can wait for it.
    /// </summary>
    public static Task<int>? Pending { get; private set; }

    /// <summary>Runs a driver call on a background thread so a stuck call cannot block the caller.</summary>
    static int WithTimeout(Func<int> call)
    {
        var t = Task.Factory.StartNew(call, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (t.Wait(CallTimeout)) { Pending = null; return t.Result; }
        Pending = t;
        return TimedOut;
    }

    public static string Describe(int rc) => rc switch
    {
        0 => "OK", 3 => "not supported by this GPU/driver", 4 => "needs administrator rights", -1 => "no NVIDIA GPU",
        TimedOut => "driver did not respond (GPU waking from power-gating?)", _ => $"NVML error {rc}",
    };
}
