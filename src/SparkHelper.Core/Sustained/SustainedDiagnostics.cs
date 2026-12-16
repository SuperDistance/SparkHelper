using System.Text.Json;
using System.Text.Json.Serialization;
using SparkHelper.Core.Config;

namespace SparkHelper.Core.Sustained;

/// <summary>Everything the feature knows, as one JSON document (CLI `spark sustained diag`, UI "Export diagnostics").</summary>
public static class SustainedDiagnostics
{
    public static string ConfiguredThermalPreset(ModeProfile? profile)
    {
        if (profile?.ThermalPreset is not { } selection) return "Firmware default";
        return profile.FanMode?.ToString() ?? $"{selection.ProviderId}:{selection.PresetId}";
    }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static object Build(PlatformIdentity id, NvpcfHealth nvpcf, AppConfig cfg, IReadOnlyList<SustainedSample> samples,
                               SustainedController? controller, HelperState? helper)
    {
        var support = SustainedProviderRegistry.BuiltIn.Resolve(id);
        var last = samples.Count > 0 ? samples[^1] : null;
        var window = samples.Where(s => last is not null && last.Time - s.Time <= SustainedController.ClassifyWindow).ToList();
        var mode = cfg.Find(cfg.CurrentMode);
        var cls = controller?.LastClassification ?? support.Classify(window, mode?.GpuMaxClockMHz, mode?.ThermalPreset);
        return new
        {
            schemaVersion = 1,
            generated = DateTime.Now,
            platform = id,
            sustainedProvider = support.Provider?.Id,
            compatibility = support.Compatibility,
            nvpcf,
            settings = cfg.Sustained.ForProvider(support.Provider?.Id),
            activeProfile = cfg.Suspended ? "Windows defaults" : cfg.CurrentMode,
            profileFanMode = ConfiguredThermalPreset(mode),
            thermalPreset = mode?.ThermalPreset,
            profileGpuCapMhz = mode?.GpuMaxClockMHz,
            current = last is null ? null : new
            {
                last.Time, last.OnAc, last.GpuW, last.GpuMhz, last.GpuUtil, last.GpuTempC, last.PState,
                reasons = last.Reasons is ulong r ? $"0x{r:X} ({Sensors.ClockEvents.Describe(r)})" : null,
                last.CpuW, last.NpuW, measuredSocW = last.MeasuredSocW, last.SocTempC, last.SocTempSource,
                last.BatteryTempC, last.BatteryTempAt, last.GpuCoreMv,
            },
            unavailable = new
            {
                pl1 = SustainedSample.Pl1Unavailable,
                pl2 = SustainedSample.Pl1Unavailable,
                fanRpm = SustainedSample.FanUnavailable,
            },
            classification = cls,
            controller = controller is null ? null : new
            {
                controller.State, controller.StateReason, controller.Attempts, controller.Successes,
                controller.ConsecutiveFailures, controller.TotalFailures, controller.DryRunDecisions, controller.LastRecovery,
                recentEvents = controller.Events.TakeLast(50),
            },
            helper = helper is null ? null : new { helper.LastReassert, helper.LastReassertResult, helper.GpuCapApplied, helper.Battery },
            sampleCount = samples.Count,
            samples = samples.TakeLast(900).Select(s => SustainedRecorder.Row(s)),
            notes = new[]
            {
                "measuredSocW is CPU cores + GPU + NPU from their meters. It leaves out the memory, the SoC fabric, the screen and the rest of the laptop (on battery the gauge reads well above it), and it is not the SoC power limit (PL1).",
                "PL1/PL2 are not readable on Windows on this model; SparkHelper never estimates them from GPU power.",
                "PlatformLimit/PolicyDecline classifications are inferred from NVML clock-event reasons and GPU power trends.",
            },
        };
    }

    public static string ToJson(object doc) => JsonSerializer.Serialize(doc, Json);

    public static string Export(object doc, string? path = null)
    {
        path ??= Path.Combine(SustainedRecorder.Folder, $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, ToJson(doc));
        return path;
    }
}
