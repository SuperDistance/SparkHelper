using SparkHelper.Core.NvApp;

namespace SparkHelper.Core.Memory;

/// <summary>
/// A workload to plan for. Workloads with a fixed footprint (a model's weights) use <see cref="GpuGB"/> on every
/// machine. Elastic ones (desktop, games) take what the machine can spare, so <see cref="Sized"/> scales them with
/// the installed memory.
/// </summary>
public sealed record WorkloadPreset(string Id, string Name, double GpuGB, string Note, Func<double, double>? Sized = null)
{
    /// <summary>Dedicated GPU memory this workload is planned with on a machine with <paramref name="installedGB"/>.</summary>
    public double GpuGBFor(double installedGB) => Sized?.Invoke(installedGB) ?? GpuGB;
}

public sealed record MemoryPlan(
    double NeedGpuGB, double MinOsGB, int RecommendedMiB, SplitProjection Split, bool Fits, bool IsCurrent, IReadOnlyList<string> Notes);

/// <summary>
/// Recommends a GPU carve-out for a workload. Rules:
///  - keep the workload in *dedicated* GPU memory (CUDA under WDDM allocates there first; spilling to shared system
///    memory works but is a slower path and competes with the OS),
///  - leave at least <c>minOsGB</c> of RAM to Windows and apps,
///  - only firmware-allowed values (min..max in firmware steps), smallest that satisfies both.
/// The recommendation is sized for the workload, not for what is set now: dedicated memory a workload does not use is
/// memory Windows cannot have. The current allocation is compared with it in the notes.
/// </summary>
public static class MemoryPlanner
{
    public const double Maximum = 1000;

    public static readonly IReadOnlyList<WorkloadPreset> Presets = new WorkloadPreset[]
    {
        new("desktop", "Desktop / office / dev", 8, "browser, IDE, video; 4 GB on machines up to 32 GB", DesktopGB),
        new("gaming", "Gaming", 32, "scales with installed memory: 16 GB of 32, 24 GB of 64, 32 GB of 128", GamingGB),
        new("sd", "Image generation (SDXL / Flux)", 16, "fp16 weights + activations"),
        new("llm-8b", "LLM 7-8B, Q4", 8, "~5 GB weights + 8k-32k context"),
        new("llm-32b", "LLM 27-32B, Q4", 24, "~19 GB weights + context"),
        new("llm-70b", "LLM 70B, Q4", 48, "~40 GB weights + context"),
        new("llm-120b", "LLM ~120B MoE, 4-bit", 72, "~63 GB weights + context"),
        new("max", "As much GPU memory as possible", Maximum, "uses the firmware maximum"),
    };

    /// <summary>Desktop work needs little dedicated memory, and the GPU can borrow shared memory for peaks.</summary>
    public static double DesktopGB(double installedGB) => installedGB <= 32 ? 4 : 8;

    /// <summary>
    /// Games: half of a 32 GB machine, then 8 GB more for each doubling (16 GB of 32, 24 GB of 64, 32 GB of 128), in
    /// 4 GB steps for the sizes in between, never under 8 GB or over 32 GB.
    /// </summary>
    public static double GamingGB(double installedGB) =>
        Math.Clamp(4 * Math.Floor(2 * Math.Log2(Math.Max(installedGB, 8) / 8) + 1e-9), 8, 32);

    /// <summary>RAM to keep for Windows unless the user says otherwise: 3/8 of installed, between 6 and 16 GB.</summary>
    public static double DefaultOsReserveGB(double installedGB) => Math.Clamp(Math.Round(installedGB * 3 / 8), 6, 16);

    /// <summary>Rough LLM memory estimate: params × bits/8 × 1.1 (overhead) + KV cache.</summary>
    public static double EstimateLlmGB(double paramsB, double bits, double contextK = 8, double kvGBPer8k = 1.0) =>
        paramsB * bits / 8 * 1.1 + kvGBPer8k * contextK / 8;

    public static MemoryPlan Plan(MemoryReport m, GpuAllocationInfo fw, double needGpuGB, double? minOsGB = null)
    {
        var notes = new List<string>();
        double installed = Math.Round(m.InstalledGB);
        double reserved = m.FirmwareReservedGB;
        double minOs = minOsGB ?? DefaultOsReserveGB(installed);
        bool maximum = needGpuGB >= Maximum - 1;
        var options = fw.Options().ToList();
        if (options.Count == 0) options = new() { fw.ActiveMiB };

        int? pick = null;
        foreach (int mib in options)
        {
            var p = UnifiedMemory.Project(installed, mib / 1024.0, reserved);
            if (mib / 1024.0 >= needGpuGB && p.OsVisibleGB >= minOs) { pick = mib; break; }
        }
        bool fits = pick is not null;
        if (!fits)
        {
            // Largest carve-out that still leaves the OS its minimum.
            pick = options.Where(mib => UnifiedMemory.Project(installed, mib / 1024.0, reserved).OsVisibleGB >= minOs).DefaultIfEmpty(options[0]).Max();
            var p = UnifiedMemory.Project(installed, pick.Value / 1024.0, reserved);
            notes.Add(maximum
                ? $"Maximum dedicated GPU memory while keeping {minOs:0.#} GB for Windows."
                : $"Needs {needGpuGB:0.#} GB but the most you can dedicate while keeping {minOs:0.#} GB for Windows is {pick / 1024.0:0.#} GB; " +
                  $"the GPU can still borrow up to {p.SharedGB:0.#} GB of shared memory (slower path).");
        }
        var split = UnifiedMemory.Project(installed, pick!.Value / 1024.0, reserved);
        bool isCurrent = Math.Abs(pick.Value - fw.ActiveMiB) < fw.StepMiB;

        // How the allocation in effect compares. It is never the recommendation just because it is large enough.
        double currentGB = fw.ActiveMiB / 1024.0;
        var cur = UnifiedMemory.Project(installed, currentGB, reserved);
        if (isCurrent)
            notes.Add("Your current allocation is the recommended one: no change needed.");
        else if (fits && currentGB >= needGpuGB)
            notes.Add($"Your current {currentGB:0.#} GB also holds this workload, but {currentGB - split.CarveoutGB:0.#} GB of it would sit unused: " +
                      $"the recommended split gives Windows {split.OsVisibleGB:0.#} GB instead of {cur.OsVisibleGB:0.#} GB.");
        else if (fits)
            notes.Add($"Your current {currentGB:0.#} GB is {needGpuGB - currentGB:0.#} GB short: the rest would come from shared memory (slower path).");
        else if (pick.Value < fw.ActiveMiB)
            notes.Add($"Your current {currentGB:0.#} GB leaves Windows {cur.OsVisibleGB:0.#} GB, under the {minOs:0.#} GB to keep.");

        if (!isCurrent) notes.Add($"Set {pick.Value} MiB ({pick.Value / 1024.0:0.#} GB) in NVIDIA app › System › Advanced › GPU Memory Allocation, then restart.");
        double tight = Math.Min(24, installed * 0.4);
        if (split.OsVisibleGB < tight) notes.Add($"Windows will have under {tight:0.#} GB: close other heavy apps while the GPU workload runs.");
        return new MemoryPlan(needGpuGB, minOs, pick.Value, split, fits, isCurrent, notes);
    }
}
