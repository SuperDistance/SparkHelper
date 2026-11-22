using SparkHelper.Core.NvApp;

namespace SparkHelper.Core.Memory;

public sealed record WorkloadPreset(string Id, string Name, double GpuGB, string Note);

public sealed record MemoryPlan(
    double NeedGpuGB, double MinOsGB, int RecommendedMiB, SplitProjection Split, bool Fits, bool IsCurrent, IReadOnlyList<string> Notes);

/// <summary>
/// Recommends a GPU carve-out for a workload. Rules:
///  - keep the workload in *dedicated* GPU memory (CUDA under WDDM allocates there first; spilling to shared system
///    memory works but is a slower path and competes with the OS),
///  - leave at least <c>minOsGB</c> of RAM to Windows and apps,
///  - only firmware-allowed values (min..max in firmware steps), smallest that satisfies both.
/// </summary>
public static class MemoryPlanner
{
    public static readonly IReadOnlyList<WorkloadPreset> Presets = new WorkloadPreset[]
    {
        new("desktop", "Desktop / office / dev", 4, "browser, IDE, video"),
        new("gaming", "Gaming", 12, "modern AAA at high settings"),
        new("sd", "Image generation (SDXL / Flux)", 16, "fp16 weights + activations"),
        new("llm-8b", "LLM 7-8B, Q4", 8, "~5 GB weights + 8k-32k context"),
        new("llm-32b", "LLM 27-32B, Q4", 24, "~19 GB weights + context"),
        new("llm-70b", "LLM 70B, Q4", 48, "~40 GB weights + context"),
        new("llm-120b", "LLM ~120B MoE, 4-bit", 72, "~63 GB weights + context"),
        new("max", "As much GPU memory as possible", 1000, "uses the firmware maximum"),
    };

    /// <summary>Rough LLM memory estimate: params × bits/8 × 1.1 (overhead) + KV cache.</summary>
    public static double EstimateLlmGB(double paramsB, double bits, double contextK = 8, double kvGBPer8k = 1.0) =>
        paramsB * bits / 8 * 1.1 + kvGBPer8k * contextK / 8;

    public static MemoryPlan Plan(MemoryReport m, GpuAllocationInfo fw, double needGpuGB, double minOsGB = 16)
    {
        var notes = new List<string>();
        double installed = Math.Round(m.InstalledGB);
        double reserved = m.FirmwareReservedGB;
        var options = fw.Options().ToList();
        if (options.Count == 0) options = new() { fw.ActiveMiB };

        int? pick = null;
        foreach (int mib in options)
        {
            var p = UnifiedMemory.Project(installed, mib / 1024.0, reserved);
            if (mib / 1024.0 >= needGpuGB && p.OsVisibleGB >= minOsGB) { pick = mib; break; }
        }
        bool fits = pick is not null;
        if (!fits)
        {
            // Largest carve-out that still leaves the OS its minimum.
            pick = options.Where(mib => UnifiedMemory.Project(installed, mib / 1024.0, reserved).OsVisibleGB >= minOsGB).DefaultIfEmpty(options[0]).Max();
            var p = UnifiedMemory.Project(installed, pick.Value / 1024.0, reserved);
            notes.Add(needGpuGB >= 999
                ? $"Maximum dedicated GPU memory while keeping {minOsGB:0} GB for Windows."
                : $"Needs {needGpuGB:0.#} GB but the most you can dedicate while keeping {minOsGB:0} GB for Windows is {pick / 1024.0:0.#} GB; " +
                  $"the GPU can still borrow up to {p.SharedGB:0.#} GB of shared memory (slower path).");
        }
        // Prefer no change: if the current allocation already satisfies the workload, keep it (avoids a restart)
        // and mention the tightest fit as an option.
        var cur = UnifiedMemory.Project(installed, fw.ActiveMiB / 1024.0, reserved);
        if (fits && needGpuGB < 999 && fw.ActiveMiB / 1024.0 >= needGpuGB && cur.OsVisibleGB >= minOsGB && Math.Abs(pick!.Value - fw.ActiveMiB) >= fw.StepMiB)
        {
            notes.Add($"Your current {fw.ActiveMiB / 1024.0:0.#} GB already fits: no change needed.");
            notes.Add($"Optional tightest fit: {pick.Value} MiB ({pick.Value / 1024.0:0.#} GB) would give Windows {UnifiedMemory.Project(installed, pick.Value / 1024.0, reserved).OsVisibleGB - cur.OsVisibleGB:0.#} GB more RAM.");
            pick = fw.ActiveMiB;
        }
        var split = UnifiedMemory.Project(installed, pick!.Value / 1024.0, reserved);
        bool isCurrent = Math.Abs(pick.Value - fw.ActiveMiB) < fw.StepMiB;
        if (!isCurrent) notes.Add($"Set {pick.Value} MiB ({pick.Value / 1024.0:0.#} GB) in NVIDIA app › System › Advanced › GPU Memory Allocation, then restart.");
        else if (notes.Count == 0) notes.Add("Your current allocation already fits this workload.");
        if (split.OsVisibleGB < 24) notes.Add("Windows will have under 24 GB: close other heavy apps while the GPU workload runs.");
        return new MemoryPlan(needGpuGB, minOsGB, pick.Value, split, fits, isCurrent, notes);
    }
}
