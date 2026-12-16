using System.Diagnostics;
using SparkHelper.Core.Native;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Memory;

public sealed record MemoryReport(
    double InstalledGB, double OsVisibleGB, double OsAvailableGB,
    double? CarveoutGB, double? CarveoutUsedGB, double? SharedGpuGB,
    double? LocalBudgetGB, double? LocalUsageGB, double? NonLocalBudgetGB, double? NonLocalUsageGB)
{
    /// <summary>
    /// The GPU's dedicated memory is carved out of system RAM (RTX Spark unified memory): Windows then sees about that
    /// much less than is installed. With a discrete GPU the dedicated memory is separate VRAM, Windows sees all the
    /// installed RAM, and there is no split to plan.
    /// </summary>
    public bool Unified => CarveoutGB is double c && c > 0 && InstalledGB - OsVisibleGB >= c * 0.9;
    /// <summary>Memory only the CPU can use (OS-visible RAM minus what the GPU may borrow).</summary>
    public double? CpuOnlyGB => SharedGpuGB is double s ? OsVisibleGB - s : null;
    public double? TotalGpuAddressableGB => CarveoutGB is double c && SharedGpuGB is double s ? c + s : null;
    /// <summary>Memory neither Windows nor the GPU carve-out sees (firmware/secure reservations), ~1.6 GB on N1X.</summary>
    public double FirmwareReservedGB => CarveoutGB is double c ? Math.Max(0, InstalledGB - c - OsVisibleGB) : 0;
}

public sealed record SplitProjection(double CarveoutGB, double SharedGB, double CpuOnlyGB, double OsVisibleGB, double GpuTotalGB);

/// <summary>
/// RTX Spark unified memory (NVIDIA porting guide, "Unified Memory Architecture"):
///  - a firmware carve-out reported by Windows as *dedicated* GPU memory,
///  - shared system memory = (post-carve-out capacity - 16 GB), clamped to 50..80 % of it,
///  - the rest is CPU-only.
/// The carve-out itself is changed by the NVIDIA app (System > Advanced > GPU Memory Allocation)
/// and takes effect after a restart.
/// </summary>
public static class UnifiedMemory
{
    const double GiB = 1024.0 * 1024 * 1024;

    public static MemoryReport Read() => ReadCore(Nvml.Read().FirstOrDefault(g => !g.IsNpu));

    static MemoryReport ReadCore(GpuReading? gpu)
    {
        Win32.GetPhysicallyInstalledSystemMemory(out ulong kb);
        var ms = new Win32.MemoryStatusEx { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32.MemoryStatusEx>() };
        Win32.GlobalMemoryStatusEx(ref ms);

        var nv = Dxgi.GetAdapters().FirstOrDefault(a => a.VendorId == 0x10DE && a.DedicatedVideoMemory > 0);

        double? carve = nv is not null ? nv.DedicatedVideoMemory / GiB : gpu?.MemTotal / GiB;
        return new MemoryReport(
            kb / 1024.0 / 1024.0, ms.TotalPhys / GiB, ms.AvailPhys / GiB,
            carve, gpu?.MemUsed / GiB, nv?.SharedSystemMemory / GiB,
            nv?.LocalBudget / GiB, nv?.LocalUsage / GiB, nv?.NonLocalBudget / GiB, nv?.NonLocalUsage / GiB);
    }

    /// <summary>
    /// What Windows would report for a given carve-out, using NVIDIA's published rule. "Post-carve-out
    /// capacity" is the OS-visible RAM, which also excludes a firmware reservation (verified on this
    /// machine: 63.9 GB visible - 16 = 47.9 GB shared, exactly what DXGI reports).
    /// </summary>
    public static SplitProjection Project(double installedGB, double carveoutGB, double firmwareReservedGB = 0)
    {
        double post = Math.Max(0, installedGB - carveoutGB - firmwareReservedGB);
        double shared = Math.Clamp(post - 16, post * 0.5, post * 0.8);
        return new SplitProjection(carveoutGB, shared, post - shared, post, carveoutGB + shared);
    }

    public static IEnumerable<SplitProjection> ProjectOptions(double installedGB, double firmwareReservedGB, double step = 16)
    {
        for (double c = step; c <= installedGB * 0.75 + 0.01; c += step) yield return Project(installedGB, c, firmwareReservedGB);
    }

    /// <summary>
    /// Projections for the exact values the firmware allows (from the NVIDIA app's allocation info),
    /// falling back to 16 GB steps when that info has not been seen yet.
    /// </summary>
    /// <summary>Overload that reuses an already-read GPU reading (avoids a second NVML pass every refresh).</summary>
    public static MemoryReport Read(Sensors.GpuReading? gpu) => ReadCore(gpu);

    public static IEnumerable<SplitProjection> ProjectOptions(MemoryReport m, NvApp.GpuAllocationInfo? fw)
    {
        double installed = Math.Round(m.InstalledGB);
        if (fw is null || fw.StepMiB <= 0) return ProjectOptions(installed, m.FirmwareReservedGB);
        // Firmware steps can be fine (512 MiB on the OmniBook = 185 values). Show round 8 GiB points that the
        // firmware actually allows, plus min, max, default and the active / requested values.
        const int Row = 8192;
        var keep = new HashSet<int> { fw.MinMiB, fw.MaxMiB, fw.DefaultMiB, fw.ActiveMiB, fw.CurrentMiB };
        var pick = fw.Options().Where(v => v % Row == 0 || keep.Contains(v)).Distinct().OrderBy(v => v);
        return pick.Select(mib => Project(installed, mib / 1024.0, m.FirmwareReservedGB)).ToList();
    }

    public static string NvidiaAppPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        @"NVIDIA Corporation\NVIDIA App\CEF\NVIDIA App.exe");

    public static bool OpenNvidiaApp()
    {
        if (!File.Exists(NvidiaAppPath)) return false;
        Process.Start(new ProcessStartInfo(NvidiaAppPath) { UseShellExecute = true });
        return true;
    }
}
