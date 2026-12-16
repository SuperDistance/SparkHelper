using SparkHelper.Core.Config;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Power;

/// <summary>What the sleep guard replaced, saved before it changes anything (crash-safe restore).</summary>
public sealed record SleepGuardRestore(uint? PowerButtonAc, uint? LidAc, DateTime At);

/// <summary>
/// While the GPU is busy on AC, makes the power button and lid do nothing (AC values only), so the laptop does not enter
/// Modern Standby mid-CUDA-job. On the RTX Spark N1X, a power-button sleep at 94 % GPU load hung Windows' PLM notification
/// client and ended in bug check 0x14F (PDC_WATCHDOG_TIMEOUT, 2026-11-24); waking under load gave 0x19C (see
/// <see cref="DisplayGuard"/>). The replaced values are saved in config before they are changed and restored when the GPU
/// has been idle for a minute, on battery, on exit, when the setting is turned off, or on the next start after a crash.
/// Battery (DC) behaviour is never changed.
/// </summary>
public sealed class SleepGuard
{
    public static readonly TimeSpan Engage = TimeSpan.FromSeconds(5), Release = TimeSpan.FromSeconds(60);
    const uint BusyPct = 40;
    public const uint DoNothing = 0;

    DateTime? _busySince, _idleSince;
    public bool Engaged { get; private set; }

    /// <summary>Pure decision (testable): should the guard be engaged after this sample?</summary>
    public bool Decide(GpuReading? g, bool? onAc, DateTime now, bool enabled)
    {
        if (!enabled || g is null || onAc != true) { _busySince = _idleSince = null; return false; }
        uint util = g.UtilPct ?? 0;
        if (util >= BusyPct) { _idleSince = null; _busySince ??= now; return Engaged || now - _busySince >= Engage; }
        _busySince = null;
        if (!Engaged) return false;
        _idleSince ??= now;
        return now - _idleSince < Release;
    }

    /// <summary>Feeds a sample; engages or releases. Returns a status message on a change, else null.</summary>
    public string? Observe(GpuReading? g, bool? onAc, DateTime now, bool enabled)
    {
        bool want = Decide(g, onAc, now, enabled);
        if (want == Engaged) return null;
        return want ? Hold() : ReleaseNow();
    }

    string Hold()
    {
        uint? button = PowerControl.GetPowerButton(true), lid = PowerControl.GetLid(true) is LidAction l ? (uint)l : null;
        // Save first: if anything below fails or the app dies, the next start can put these back.
        var restore = new SleepGuardRestore(button is uint b && b != DoNothing ? b : null, lid is uint d && d != DoNothing ? d : null, DateTime.Now);
        AppConfig.Update(c => c.SleepGuardRestore = restore);
        using (PowerControl.BeginBatch())
        {
            if (restore.PowerButtonAc is not null) PowerControl.SetPowerButton(true, DoNothing);
            if (restore.LidAc is not null) PowerControl.SetLid(true, LidAction.DoNothing);
        }
        Engaged = true;
        return "GPU busy on AC: power button and lid won't sleep the laptop until the GPU is idle (avoids a standby hang).";
    }

    string ReleaseNow()
    {
        RestoreSaved();
        Engaged = false;
        return "GPU idle: power button and lid work normally again.";
    }

    /// <summary>Puts back saved values (also after a crash: call at startup). Returns true when something was restored.</summary>
    public static bool RestoreSaved()
    {
        var saved = AppConfig.Load().SleepGuardRestore;
        if (saved is null) return false;
        using (PowerControl.BeginBatch())
        {
            if (saved.PowerButtonAc is uint b && PowerControl.GetPowerButton(true) == DoNothing) PowerControl.SetPowerButton(true, b);
            if (saved.LidAc is uint l && PowerControl.GetLid(true) == LidAction.DoNothing) PowerControl.SetLid(true, (LidAction)l);
        }
        AppConfig.Update(c => c.SleepGuardRestore = null);
        return true;
    }
}
