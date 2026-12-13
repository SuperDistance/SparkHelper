using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sustained;

namespace SparkHelper.Tests.Examples;

// A worked example of the two built-in provider types, for a laptop that does not exist ("Example Book 16").
//
// To add your laptop: copy these classes into src/SparkHelper.Core, replace the firmware calls and the numbers with
// ones you measured, and add them to ThermalPresetRegistry.BuiltIn and SustainedProviderRegistry.BuiltIn.
// docs/THERMAL-PROVIDERS.md walks through each step.
//
// The example lives in the test project so it always compiles against the current interfaces, and
// LaptopProviderExampleTests checks the rules every provider has to keep.

/// <summary>Firmware thermal presets: the catalog, how to read the active one, how to write one.</summary>
internal sealed class ExampleThermalPresets(Func<bool> isPresent, Func<byte?> read, Func<byte, bool> write) : IThermalPresets
{
    /// <summary>
    /// ID of the firmware interface this provider needs. Add its presence check to FirmwareInterfaces.Probes so
    /// PlatformIdentity.Has can answer for it without your provider touching hardware during detection.
    /// </summary>
    public const string InterfaceId = "example-ec";
    public const string ProviderId = "example";
    public const string Board = "EX16";

    // Preset IDs are what config.json stores, so never rename one. The byte is what this firmware expects.
    static readonly (string Id, byte Value, string Label, string? Warning)[] Presets =
    [
        ("auto", 0, "Automatic (firmware default)", null),
        ("performance", 1, "Performance (strongest fan)", null),
        ("silent", 2, "Silent", "Silent caps the GPU at about 10 W under load on this model."),
    ];

    public ThermalPresetProvider Description { get; } = new(ProviderId, "Example firmware thermal mode",
        Array.AsReadOnly(Presets.Select(p => new ThermalPreset(p.Id, p.Label, p.Warning)).ToArray()), DefaultPresetId: "auto");

    /// <summary>Only "is the interface there". Cheap, read-only, no administrator rights, no firmware call.</summary>
    public bool IsPresent => isPresent();

    /// <summary>
    /// Null only on the exact model you measured. The same firmware interface on another model may map the same byte
    /// to a different fan or power table, so there the registry keeps the provider off until the user opts in.
    /// </summary>
    public string? Unvalidated(PlatformIdentity identity) => IsExampleBook16(identity) ? null
        : $"The Example firmware thermal modes were validated only on the Example Book 16 (board {Board}). This is {identity.Describe()}.";

    public static bool IsExampleBook16(PlatformIdentity identity) =>
        identity.Manufacturer == "Example" && identity.Model?.Contains("Book 16") == true && identity.Board == Board;

    /// <summary>Optional: words the CLI accepts besides the preset IDs.</summary>
    public string? ParseAlias(string word) => word.Equals("quiet", StringComparison.OrdinalIgnoreCase) ? "silent" : null;

    /// <summary>The active preset, or null when the firmware does not answer. May need administrator rights.</summary>
    public string? ReadCurrentId() => read() is byte value ? Presets.FirstOrDefault(p => p.Value == value).Id : null;

    /// <summary>Write, then read back. Report Failed when the read-back differs: never claim a write you did not see land.</summary>
    public ProfileApplyStep Apply(string presetId)
    {
        var preset = Presets.FirstOrDefault(p => p.Id == presetId);
        if (preset.Id is null) return new("fanMode", ProfileStepStatus.Skipped, $"Example thermal mode '{presetId}' is unavailable.");
        if (read() == preset.Value) return new("fanMode", ProfileStepStatus.Applied, $"Thermal mode {preset.Label}: already active", Unchanged: true);
        if (!write(preset.Value)) return new("fanMode", ProfileStepStatus.Failed, $"Thermal mode {preset.Label}: the firmware refused the write");
        return read() == preset.Value
            ? new("fanMode", ProfileStepStatus.Applied, $"Thermal mode -> {preset.Label}: OK")
            : new("fanMode", ProfileStepStatus.Failed, $"Thermal mode {preset.Label}: written, read-back differs");
    }
}

/// <summary>
/// Sustained performance: when re-sending the performance preset restores a power budget the firmware lets decline.
/// Only add one if you measured that behaviour on your laptop; most laptops need only the thermal presets above.
/// </summary>
internal sealed class ExampleSustainedProvider(ExampleThermalPresets thermal, Func<double?> readBatteryC) : ISustainedProvider
{
    /// <summary>BIOS versions on which you reproduced the decline and the recovery. Anything else stays monitor-only.</summary>
    static readonly string[] ValidatedBios = ["1.08"];

    public string Id => "example-book16";
    /// <summary>Must be a preset of your own thermal provider (LaptopProviderExampleTests checks this).</summary>
    public ThermalPresetSelection PerformancePreset { get; } = new(ExampleThermalPresets.ProviderId, "performance");

    /// <summary>Shown before the user approves writes: what is written, how often, and what it costs them.</summary>
    public string ApprovalText =>
        "Experimental sustained performance re-sends the Example firmware's Performance thermal mode when GPU power " +
        "declines under load, at most once per minimum interval, only on AC and below the temperature guards. The laptop " +
        "runs hotter and louder. Validated on the Example Book 16 with BIOS 1.08.";

    /// <summary>
    /// Read-only and from <paramref name="identity"/> alone, so tests can describe any laptop. Unsupported for another
    /// model (say which part did not match), UnverifiedFirmware for the right model with firmware you did not check.
    /// </summary>
    public Compatibility Probe(PlatformIdentity identity)
    {
        if (!ExampleThermalPresets.IsExampleBook16(identity))
            return new(CompatibilityLevel.Unsupported, $"Not an Example Book 16 ({identity.Describe()}); monitor only.");
        if (!identity.Has(ExampleThermalPresets.InterfaceId))
            return new(CompatibilityLevel.Unsupported, "Example EC interface not found; monitor only.");
        return ValidatedBios.Contains(identity.BiosVersion)
            ? new(CompatibilityLevel.Validated, $"Example Book 16 ({ExampleThermalPresets.Board}), BIOS {identity.BiosVersion}: re-send verified.")
            : new(CompatibilityLevel.UnverifiedFirmware, $"BIOS {identity.BiosVersion ?? "unknown"} not verified; monitor only.");
    }

    /// <summary>A null preset means the profile leaves the firmware default in place.</summary>
    public bool Recognizes(ThermalPresetSelection? preset) => preset is null || preset.ProviderId == ExampleThermalPresets.ProviderId;

    /// <summary>Why a re-send must not happen for this preset, or null. Never re-send a preset that limits power.</summary>
    public string? Refusal(ThermalPresetSelection? preset) => preset switch
    {
        null => null,
        { ProviderId: not ExampleThermalPresets.ProviderId } => "the active profile uses another vendor's thermal preset",
        { PresetId: "silent" } => "the profile uses the power-limited Silent mode",
        _ => null,
    };

    /// <summary>Which ACPI thermal zone is the chip. Fall back to the hottest zone when yours is missing.</summary>
    public (double? C, string? Source) SocTemperature(IReadOnlyDictionary<string, double> zones)
    {
        foreach (var (name, value) in zones)
            if (name.Contains("CPUZ", StringComparison.OrdinalIgnoreCase)) return SustainedSample.Plausible(value, name);
        return SustainedSample.HottestZone(zones);
    }

    /// <summary>The elevated helper refuses to write without a battery temperature, so return a real reading or null.</summary>
    public double? ReadBatteryC() => readBatteryC();

    /// <summary>The one write this feature makes. It runs elevated, after every guard has been re-checked.</summary>
    public ProfileApplyStep Reassert(ThermalPresetSelection? preset) => Refusal(preset) is string why
        ? new("fanMode", ProfileStepStatus.Skipped, why)
        : thermal.Apply(preset?.PresetId ?? "auto");

    /// <summary>Start from the shared classifier; refine it only with signatures you measured.</summary>
    public Classification Classify(IReadOnlyList<SustainedSample> window, uint? capMhz, ThermalPresetSelection? preset) =>
        ThrottleClassifier.Classify(window, capMhz, preset?.PresetId == "silent" ? "Example Silent" : null);

    /// <summary>A sentence describing the decline when it is time to re-send, otherwise null.</summary>
    public string? DetectDecline(IReadOnlyList<SustainedSample> window, Classification classification, DateTime? lastWrite, double? reference) =>
        classification.Kind is Bottleneck.PlatformLimit or Bottleneck.PolicyDecline ? classification.Explanation : null;

    /// <summary>
    /// Did the write help? true/false, or null when it cannot be judged (the load stopped). Three false verdicts in a
    /// row fault the controller, so judge only what you can tell apart from noise.
    /// </summary>
    public RecoveryVerdict Verify(IReadOnlyList<SustainedSample> before, IReadOnlyList<SustainedSample> after, double? reference)
    {
        var busy = after.Where(s => s.Busy && s.GpuW is not null).ToList();
        if (busy.Count < Math.Max(3, after.Count / 2)) return new(null, "GPU load stopped during verification; recovery not judged.");
        double pre = before.Where(s => s.GpuW is not null).Select(s => s.GpuW!.Value).DefaultIfEmpty().Average();
        double post = busy.Average(s => s.GpuW!.Value);
        return new(post >= pre + 4, $"{(post >= pre + 4 ? "Recovered" : "no recovery")}: GPU {pre:0} → {post:0} W.", post);
    }
}
