using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;

namespace SparkHelper.Core.Sensors;

/// <summary>
/// Notices the RTX Spark GPU being held in P8 (~800 MHz, a few watts) while it is busy and no clock cap is configured,
/// so the cause is reported instead of silently costing 3-5x throughput. On the HP OmniBook X N1X the firmware fan modes
/// Cool and Quiet do exactly this; clock-event reason 0x400 is the firmware/platform limit.
/// </summary>
public sealed class GpuClampCheck(ThermalPresetRegistry? registry = null)
{
    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(10);
    DateTime? _since;
    bool _reported;

    /// <summary>Instant test: busy (≥50 % util) but in P8 below 1 GHz without a configured cap below 1 GHz.</summary>
    public static bool LooksClamped(GpuReading g, ModeProfile? mode) =>
        g is { IsNpu: false, UtilPct: >= 50, PState: 8, ClockMHz: < 1000 } &&
        !(mode?.GpuMaxClockMHz is uint cap && cap is > 0 and < 1000);

    /// <summary>Feed every sample; returns a message once per episode after the clamp held for <see cref="Hold"/>.</summary>
    public string? Observe(GpuReading? g, ModeProfile? mode, DateTime now)
    {
        if (g is null || !LooksClamped(g, mode)) { _since = null; _reported = false; return null; }
        _since ??= now;
        if (_reported || now - _since < Hold) return null;
        _reported = true;
        return Explain(g, mode, registry);
    }

    public static string Explain(GpuReading g, ModeProfile? mode, ThermalPresetRegistry? registry = null)
    {
        string what = $"GPU held at {g.ClockMHz} MHz / {g.PowerW:0} W while {g.UtilPct}% busy";
        if (mode?.ThermalPreset is { } selection &&
            (registry ?? ThermalPresetRegistry.BuiltIn).Resolve(selection).Preset is { Warning: { Length: > 0 } warning } preset)
            return $"{what}. The {mode.Name} profile requests {preset.Label}. {warning}";
        if ((g.ClockEventReasons & 0x400) != 0)
            return $"{what}: held by the firmware power limit (reason 0x400). Check the active firmware thermal preset.";
        return $"{what}: no clock cap is set; reasons {g.ReasonsText}.";
    }
}
