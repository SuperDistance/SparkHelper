using SparkHelper.Core.Config;
using SparkHelper.Core.NvApp;

namespace SparkHelper.Core.Memory;

public enum AllocationSource { NvidiaApp, Cached, Estimated }

public sealed record AllocationView(GpuAllocationInfo Info, AllocationSource Source, DateTime SeenAt)
{
    public string SourceText => Source switch
    {
        AllocationSource.NvidiaApp => "firmware (via NVIDIA app)",
        AllocationSource.Cached => $"firmware, cached {SeenAt:g}",
        _ => "estimated (open NVIDIA app › System › Advanced once for exact firmware limits)",
    };
}

/// <summary>
/// Self-contained view of the firmware GPU-memory allocation. SparkHelper does not depend on the NVIDIA app at runtime:
///  1. the newest entry in the NVIDIA app's console.log is used when present (read only when the file changes),
///  2. it is persisted in SparkHelper's config, so it survives NVIDIA app restarts (which clear that log),
///  3. otherwise limits are estimated from the installed memory, and the active value always comes from DXGI.
/// The active allocation is reconciled with DXGI, so a restart that applied a pending change is detected on our own.
/// </summary>
public static class AllocationStore
{
    static (DateTime Mtime, long Len, GpuAllocationInfo? Info) _logCache;

    public static AllocationView Get(AppConfig cfg, MemoryReport m)
    {
        var fromLog = ReadLogCached();
        AllocationView view;
        if (fromLog is not null)
        {
            if (cfg.LastAllocation is null || cfg.LastAllocation.LoggedAt < fromLog.LoggedAt)
            {
                var seen = DateTime.Now;
                cfg.LastAllocation = fromLog;
                cfg.LastAllocationSeen = seen;
                try { AppConfig.Update(c => { c.LastAllocation = fromLog; c.LastAllocationSeen = seen; }); }
                catch (IOException) { }   // cache only; retried on the next read
            }
            view = new(cfg.LastAllocation, AllocationSource.NvidiaApp, cfg.LastAllocationSeen ?? DateTime.Now);
        }
        else if (cfg.LastAllocation is not null)
            view = new(cfg.LastAllocation, AllocationSource.Cached, cfg.LastAllocationSeen ?? cfg.LastAllocation.LoggedAt);
        else
            view = new(Estimate(m), AllocationSource.Estimated, DateTime.Now);

        return view with { Info = Reconcile(view.Info, m) };
    }

    /// <summary>DXGI is the ground truth for what is active right now (dedicated = carve-out, MiB).</summary>
    internal static GpuAllocationInfo Reconcile(GpuAllocationInfo i, MemoryReport m)
    {
        if (m.CarveoutGB is not double gb) return i;
        int liveMiB = (int)Math.Round(gb * 1024);
        // DXGI reports the carve-out minus the driver's own reservation (14 MiB on N1X), so compare with a tolerance.
        int tol = Math.Max(64, i.StepMiB / 2);
        if (Math.Abs(liveMiB - i.ActiveMiB) <= tol) return i;
        // Active changed since we last saw the firmware values: a restart applied the requested value (or something else changed it).
        bool appliedRequest = Math.Abs(liveMiB - i.CurrentMiB) <= tol;
        int snapped = appliedRequest ? i.CurrentMiB : SnapToStep(liveMiB, i);
        return i with { ActiveMiB = snapped, CurrentMiB = snapped, RestorePending = false };
    }

    static int SnapToStep(int mib, GpuAllocationInfo i)
    {
        if (i.StepMiB <= 0) return mib;
        int k = (int)Math.Round((mib - i.MinMiB) / (double)i.StepMiB);
        return Math.Clamp(i.MinMiB + k * i.StepMiB, i.MinMiB, i.MaxMiB);
    }

    /// <summary>
    /// Fallback limits. Measured on a 128 GB N1X: 4096..98304 MiB in 512 MiB steps, default 64000 MiB (= half of
    /// installed, rounded to 1000s). Other SKUs scale the max with installed memory (75 %).
    /// </summary>
    public static GpuAllocationInfo Estimate(MemoryReport m)
    {
        int installedGB = (int)Math.Round(m.InstalledGB);
        int active = m.CarveoutGB is double gb ? (int)Math.Round(gb * 1024) : installedGB * 512;
        int max = installedGB * 1024 * 3 / 4;
        int def = installedGB * 1000 / 2;
        return new GpuAllocationInfo(DateTime.MinValue, active, active, 4096, max, def, 512, active != def, false, installedGB, false, false, false);
    }

    static GpuAllocationInfo? ReadLogCached()
    {
        try
        {
            var fi = new FileInfo(NvAppAllocationLog.ConsoleLogPath);
            if (!fi.Exists) return null;
            if (fi.LastWriteTimeUtc == _logCache.Mtime && fi.Length == _logCache.Len) return _logCache.Info;
            var info = NvAppAllocationLog.TryRead();
            _logCache = (fi.LastWriteTimeUtc, fi.Length, info);
            return info;
        }
        catch { return null; }
    }
}
