using SparkHelper.Core.Config;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Power;

/// <summary>The CPU energy preferences GPU first replaced, saved before it changes anything (crash-safe restore).</summary>
public sealed record GpuFirstRestore(uint? EAc, uint? EDc, uint? PAc, uint? PDc, DateTime At);

/// <summary>
/// While the GPU is busy, sets the CPU's energy/performance preference to 100 (most efficient) on AC and battery, so the
/// CPU side takes less of the SoC power budget it shares with the GPU. On N1X the CPU and GPU draw from one SoC limit;
/// on an MSI Prestige N16 (Linux) the same change moved about 8 W to the GPU (NVIDIA open-gpu-kernel-modules issue 1521).
/// Vendor-neutral: it only writes a Windows power setting, no firmware call. The replaced values are saved in config
/// first and restored after the GPU has been idle for a minute, when the setting is turned off, on exit, or on the next
/// start after a crash. A value is put back only while it still reads 100, so a change made meanwhile is kept.
/// </summary>
public sealed class GpuFirst
{
    public static readonly TimeSpan Engage = TimeSpan.FromSeconds(10), Release = TimeSpan.FromSeconds(60);
    public const uint BusyPct = 40, Efficient = 100;

    DateTime? _busySince, _idleSince;
    public bool Engaged { get; private set; }

    /// <summary>Pure decision (testable): should GPU first be engaged after this sample?</summary>
    public bool Decide(GpuReading? g, DateTime now, bool enabled)
    {
        if (!enabled || g is null) { _busySince = _idleSince = null; return false; }
        if ((g.UtilPct ?? 0) >= BusyPct) { _idleSince = null; _busySince ??= now; return Engaged || now - _busySince >= Engage; }
        _busySince = null;
        if (!Engaged) return false;
        _idleSince ??= now;
        return now - _idleSince < Release;
    }

    /// <summary>Feeds a sample; engages or releases. Returns a status message on a change, else null.</summary>
    public string? Observe(GpuReading? g, DateTime now, bool enabled)
    {
        bool want = Decide(g, now, enabled);
        if (want == Engaged) return null;
        if (want) { Hold(); return "GPU busy: CPU set to save power, so the GPU gets more of the shared power budget."; }
        RestoreSaved();
        Engaged = false;
        return "GPU idle: CPU energy preference is back to the profile's.";
    }

    /// <summary>
    /// After a profile was applied while engaged: the profile wrote its own preferences, so take those as the values to
    /// restore and set 100 again.
    /// </summary>
    public void Reassert() { if (Engaged) Hold(); }

    void Hold()
    {
        var before = AppConfig.Load().GpuFirstRestore;
        // A value that already reads 100 while an earlier save holds another one (a profile apply that did not get
        // through) keeps the earlier value; otherwise the current one is what comes back.
        var restore = Snapshot(PowerControl.GetEpp(true), PowerControl.GetEpp(false), PowerControl.GetEpp(true, true),
            PowerControl.GetEpp(false, true), before, DateTime.Now);
        AppConfig.Update(c => c.GpuFirstRestore = restore);   // save first: a crash below still restores at next start
        using (PowerControl.BeginBatch())
        {
            PowerControl.SetEpp(true, Efficient, false);
            PowerControl.SetEpp(false, Efficient, false);
            PowerControl.SetEpp(true, Efficient, true);
            PowerControl.SetEpp(false, Efficient, true);
        }
        Engaged = true;
    }

    internal static GpuFirstRestore Snapshot(uint? eAc, uint? eDc, uint? pAc, uint? pDc, GpuFirstRestore? before, DateTime at)
    {
        static uint? Keep(uint? now, uint? earlier) => now == Efficient && earlier is uint e && e != Efficient ? e : now;
        return new(Keep(eAc, before?.EAc), Keep(eDc, before?.EDc), Keep(pAc, before?.PAc), Keep(pDc, before?.PDc), at);
    }

    /// <summary>The values to write back: only where the setting still reads 100 and the saved value differs.</summary>
    internal static IEnumerable<(bool Ac, bool PCores, uint Value)> Plan(GpuFirstRestore saved, Func<bool, bool, uint?> read)
    {
        foreach (var (ac, p, v) in new[] { (true, false, saved.EAc), (false, false, saved.EDc), (true, true, saved.PAc), (false, true, saved.PDc) })
            if (v is uint value && value != Efficient && read(ac, p) == Efficient) yield return (ac, p, value);
    }

    /// <summary>Puts back saved values (also after a crash: call at startup). Returns true when a saved set existed.</summary>
    public static bool RestoreSaved()
    {
        var saved = AppConfig.Load().GpuFirstRestore;
        if (saved is null) return false;
        using (PowerControl.BeginBatch())
            foreach (var (ac, p, v) in Plan(saved, (a, pc) => PowerControl.GetEpp(a, pc)).ToList())
                PowerControl.SetEpp(ac, v, p);
        AppConfig.Update(c => c.GpuFirstRestore = null);
        return true;
    }
}
