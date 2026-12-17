using System.Runtime.InteropServices;
using SparkHelper.Core.Native;

namespace SparkHelper.Core.Power;

public enum PowerOverlay { Efficiency, Balanced, Performance, Unknown }

public enum BoostMode : uint
{
    Disabled = 0, Enabled = 1, Aggressive = 2, EfficientEnabled = 3, EfficientAggressive = 4,
    AggressiveAtGuaranteed = 5, EfficientAggressiveAtGuaranteed = 6,
}

public enum LidAction : uint { DoNothing = 0, Sleep = 1, Hibernate = 2, ShutDown = 3 }

/// <summary>ACPI system cooling policy: Active = raise fan speed before slowing the processor.</summary>
public enum CoolingPolicy : uint { Passive = 0, Active = 1 }

/// <summary>
/// Everything Windows itself lets a normal user tune. On RTX Spark the firmware owns the
/// package power limit (45-80 W class) and the fan curve; these are the levers on top of it.
/// </summary>
public static class PowerControl
{
    public static readonly Guid OverlayEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    public static readonly Guid OverlayBalanced = Guid.Empty;
    public static readonly Guid OverlayPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    static readonly Guid ProcThrottleMax = new("bc5038f7-23e0-4960-96da-33abaf5935ec");   // all cores / class 0
    static readonly Guid ProcThrottleMax1 = new("bc5038f7-23e0-4960-96da-33abaf5935ed");  // efficiency class 1 (P cores)
    static readonly Guid PerfBoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
    static readonly Guid SysCoolPol = new("94d3a615-a899-4ac5-ae2b-e4d8f634367f");
    // CPPC controls; "...1" variants apply to efficiency class 1 (the P cores on hybrid CPUs).
    static readonly Guid ProcFreqMax = new("75b0ae3f-bce0-45a7-8c89-c9611c25e100");
    static readonly Guid ProcFreqMax1 = new("75b0ae3f-bce0-45a7-8c89-c9611c25e101");
    static readonly Guid PerfEpp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    static readonly Guid PerfEpp1 = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864");
    static readonly Guid SubButtons = new("4f971e89-eebd-4455-a8de-9e59040e7347");
    static readonly Guid LidActionSetting = new("5ca83367-6e45-459f-a27b-476b1d01c936");
    /// <summary>Power button action: 0 do nothing, 1 sleep, 2 hibernate, 3 shut down, 4 turn off the display.</summary>
    static readonly Guid PowerButtonSetting = new("7648efa3-dd9c-4e3e-b566-50f929386280");

    public static Guid ActiveScheme()
    {
        if (Win32.PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0) return Guid.Empty;
        try { return Marshal.PtrToStructure<Guid>(ptr); } finally { Win32.LocalFree(ptr); }
    }

    // ---- Power mode slider (overlay)
    public static PowerOverlay GetOverlay()
    {
        if (Win32.PowerGetEffectiveOverlayScheme(out var g) != 0) return PowerOverlay.Unknown;
        if (g == OverlayEfficiency) return PowerOverlay.Efficiency;
        if (g == OverlayPerformance) return PowerOverlay.Performance;
        if (g == OverlayBalanced) return PowerOverlay.Balanced;
        return PowerOverlay.Unknown;
    }

    /// <summary>Windows Energy Saver pins the power mode to Efficiency and silently ignores overlay changes.</summary>
    public static bool EnergySaverOn
    {
        get
        {
            try
            {
                return Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power", "EnergySaverState", 0) is int v && v == 1;
            }
            catch { return false; }
        }
    }

    public const uint StatusEnergySaver = 0xE5E5;

    public static uint SetOverlay(PowerOverlay mode)
    {
        if (EnergySaverOn && mode != PowerOverlay.Efficiency) return StatusEnergySaver;
        if (mode != PowerOverlay.Unknown && GetOverlay() == mode) return 0;   // already active: no policy reset
        var g = mode switch
        {
            PowerOverlay.Efficiency => OverlayEfficiency,
            PowerOverlay.Performance => OverlayPerformance,
            _ => OverlayBalanced,
        };
        return Win32.PowerSetActiveOverlayScheme(ref g);
    }

    public static PowerOverlay ParseOverlay(string s) => s.ToLowerInvariant() switch
    {
        "efficiency" or "silent" or "battery" => PowerOverlay.Efficiency,
        "performance" or "turbo" or "best" => PowerOverlay.Performance,
        _ => PowerOverlay.Balanced,
    };

    // ---- Generic scheme values
    static uint? Read(Guid sub, Guid setting, bool ac)
    {
        var scheme = ActiveScheme();
        uint st = ac ? Win32.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint v)
                     : Win32.PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out v);
        return st == 0 ? v : null;
    }

    // Each PowerSetActiveScheme makes Windows reset the policy (System log, UserModePowerService event 12) and re-plumb
    // power state to drivers; a profile used to cause ~16 of them in one second. Writes that change nothing are skipped,
    // and inside BeginBatch() the scheme is re-activated once at the end.
    [ThreadStatic] static int _batchDepth;
    [ThreadStatic] static bool _batchDirty;

    /// <summary>Defers re-activating the power scheme until the returned scope is disposed (once, and only if a value changed).</summary>
    public static IDisposable BeginBatch() { _batchDepth++; return new BatchScope(); }

    sealed class BatchScope : IDisposable
    {
        bool _done;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            if (--_batchDepth > 0 || !_batchDirty) return;
            _batchDirty = false;
            var scheme = ActiveScheme();
            Win32.PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        }
    }

    static uint Write(Guid sub, Guid setting, bool ac, uint value)
    {
        if (Read(sub, setting, ac) == value) return 0;   // already set: no write, no scheme reset
        var scheme = ActiveScheme();
        uint st = ac ? Win32.PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value)
                     : Win32.PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value);
        if (st != 0) return st;
        if (_batchDepth > 0) { _batchDirty = true; return 0; }
        return Win32.PowerSetActiveScheme(IntPtr.Zero, ref scheme);   // re-apply so the change takes effect now
    }

    // ---- CPU cap (the only CPU power lever Windows exposes on this platform)
    public static uint? GetCpuMax(bool ac) => Read(SubProcessor, ProcThrottleMax, ac);
    public static uint? GetCpuMaxPCores(bool ac) => Read(SubProcessor, ProcThrottleMax1, ac);

    /// <summary>Caps maximum processor state for all cores (and the P-core class setting) in percent.</summary>
    public static uint SetCpuMax(bool ac, uint percent)
    {
        percent = Math.Clamp(percent, 5u, 100u);
        uint a = Write(SubProcessor, ProcThrottleMax, ac, percent);
        uint b = Write(SubProcessor, ProcThrottleMax1, ac, percent);
        return a != 0 ? a : b;
    }

    public static BoostMode? GetBoost(bool ac) => Read(SubProcessor, PerfBoostMode, ac) is uint v ? (BoostMode)v : null;
    public static uint SetBoost(bool ac, BoostMode mode) => Write(SubProcessor, PerfBoostMode, ac, (uint)mode);

    // ---- CPU frequency cap (MHz, 0 = no cap): a vendor-neutral CPU power limit on CPPC systems.
    public static uint? GetCpuFreqMax(bool ac, bool pCores = false) => Read(SubProcessor, pCores ? ProcFreqMax1 : ProcFreqMax, ac);
    public static uint SetCpuFreqMax(bool ac, uint mhz, bool? pCoresOnly = null)
    {
        uint a = pCoresOnly == true ? 0 : Write(SubProcessor, ProcFreqMax, ac, mhz);
        uint b = pCoresOnly == false ? 0 : Write(SubProcessor, ProcFreqMax1, ac, mhz);
        return a != 0 ? a : b;
    }

    // ---- Energy/performance preference (0 = performance ... 100 = efficiency). Honoured by firmware in autonomous CPPC.
    public static uint? GetEpp(bool ac, bool pCores = false) => Read(SubProcessor, pCores ? PerfEpp1 : PerfEpp, ac);
    public static uint SetEpp(bool ac, uint value, bool pCores) => Write(SubProcessor, pCores ? PerfEpp1 : PerfEpp, ac, Math.Min(value, 100u));

    public static CoolingPolicy? GetCooling(bool ac) => Read(SubProcessor, SysCoolPol, ac) switch
    {
        (uint)CoolingPolicy.Active => CoolingPolicy.Active,
        (uint)CoolingPolicy.Passive => CoolingPolicy.Passive,
        _ => null,
    };

    public static uint SetCooling(bool ac, CoolingPolicy policy)
    {
        var scheme = ActiveScheme();
        var subgroup = SubProcessor;
        var setting = SysCoolPol;
        uint ReadIndex(out uint value) => ac ? Win32.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value)
                                            : Win32.PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value);
        uint WriteIndex(uint value) => ac ? Win32.PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, value)
                                          : Win32.PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, value);

        uint status = ReadIndex(out uint original);
        if (status != 0 || original == (uint)policy) return status;
        status = WriteIndex((uint)policy);
        if (status != 0) return status;
        // Inside BeginBatch() the scope re-activates the scheme once at the end, as for every other setting; the
        // activate-or-roll-back below is for a change on its own (the cooling policy picker).
        if (_batchDepth > 0) { _batchDirty = true; return 0; }
        const uint ErrorRetry = 1237;
        status = ActiveScheme() == scheme ? Win32.PowerSetActiveScheme(IntPtr.Zero, ref scheme) : ErrorRetry;
        if (status != 0) WriteIndex(original);
        return status;
    }

    public static LidAction? GetLid(bool ac) => Read(SubButtons, LidActionSetting, ac) is uint v ? (LidAction)v : null;
    public static uint SetLid(bool ac, LidAction action) => Write(SubButtons, LidActionSetting, ac, (uint)action);

    public static uint? GetPowerButton(bool ac) => Read(SubButtons, PowerButtonSetting, ac);
    public static uint SetPowerButton(bool ac, uint action) => Write(SubButtons, PowerButtonSetting, ac, Math.Min(action, 4u));
}
