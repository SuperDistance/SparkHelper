using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;

namespace SparkHelper.Core.Sustained;

public sealed class HpN1xSustainedProvider : ISustainedProvider
{
    public const string ProviderId = "hp-n1x";
    public string Id => ProviderId;
    public ThermalPresetSelection PerformancePreset { get; } = new(HpThermalPresets.ProviderId, "performance");
    public string ApprovalText =>
        "Experimental sustained performance re-sends HP's thermal-profile command (WMI 0x4C → \\_SB.WMID.STPS → EC 0x95) " +
        "whenever the GPU shows the platform power-policy decline, at most once per minimum interval, only on AC, only with " +
        "SoC temperature below the guard, and verifies each recovery. It keeps the SoC at its full OEM budget for longer, so " +
        "the laptop runs hotter (SoC up to ~95 °C under load) and the fans louder. HP firmware thermal protection stays active. " +
        "SparkHelper validated this undocumented firmware behaviour on the HP OmniBook X 14 with BIOS F.06.";

    public Compatibility Probe(PlatformIdentity identity) => HpN1xCompatibility.Evaluate(identity);
    internal static FirmwareThermal? Target(ThermalPresetSelection? preset) =>
        preset is null ? FirmwareThermal.Adaptive : HpThermalPresets.ToLegacy(preset);
    public bool Recognizes(ThermalPresetSelection? preset) => Target(preset) is not null;
    public string? Refusal(ThermalPresetSelection? preset) => Target(preset) switch
    {
        null => "the active profile has no compatible HP thermal preset",
        var target when HpThermalProfile.LimitsPower(target) => "profile uses a power-limited fan mode (Cool/Quiet)",
        _ => null,
    };
    /// <summary>
    /// SoC temperature: the HP DSDT thermal zone TSOC (fed by the firmware's PTJK SoC junction temperature) when present,
    /// otherwise the hottest ACPI thermal zone.
    /// </summary>
    public (double? C, string? Source) SocTemperature(IReadOnlyDictionary<string, double> zones)
    {
        foreach (var (k, v) in zones) if (k.Contains("TSOC", StringComparison.OrdinalIgnoreCase)) return SustainedSample.Plausible(v, k);
        return SustainedSample.HottestZone(zones);
    }

    public double? ReadBatteryC() => HpBattery.ReadTemperatureC();
    public ProfileApplyStep Reassert(ThermalPresetSelection? preset) => Refusal(preset) is string why
        ? new("fanMode", ProfileStepStatus.Skipped, why) : HpThermalProfile.Reassert(Target(preset)!.Value);
    // On the validated F.06 board, 0x400 also persisted at 2.5–2.6 GHz under steady load. Reasserting did
    // nothing there. Confirm the floor with contemporaneous busy, limited, reduced-clock samples before acting.
    const uint FloorClockCeilingMhz = 2400;

    public Classification Classify(IReadOnlyList<SustainedSample> window, uint? capMhz, ThermalPresetSelection? preset)
    {
        var mode = Target(preset);
        var result = ThrottleClassifier.Classify(window, capMhz, HpThermalProfile.LimitsPower(mode) ? $"HP {mode}" : null);
        if (result.Kind != Bottleneck.PlatformLimit) return result;
        var latest = window[^1];
        var recent = window.Where(s => latest.Time - s.Time <= TimeSpan.FromSeconds(10)).ToArray();
        if (AtFloor(latest) && recent.Count(AtFloor) >= recent.Length * 0.6) return result;
        return result with
        {
            Kind = Bottleneck.UnconfirmedPlatformLimit,
            Explanation = $"NVML reported 0x400, but recent samples do not confirm the HP recovery signature " +
                $"(busy GPU with 0x400 and clock below {FloorClockCeilingMhz} MHz). Monitoring only.",
        };
    }

    static bool AtFloor(SustainedSample s) => s.Busy && s.HasReason(ThrottleClassifier.Reliability)
        && s.GpuMhz is > 0 and < FloorClockCeilingMhz;

    public string? DetectDecline(IReadOnlyList<SustainedSample> window, Classification classification, DateTime? lastWrite, double? reference) =>
        BudgetDrop(window[^1].Time, window, classification, lastWrite, reference) ??
        (classification.Kind is Bottleneck.PlatformLimit or Bottleneck.PolicyDecline ? classification.Explanation : null);

    /// <summary>
    /// The decline starts ~2 min after each write and runs ~0.1 W/s. The slope test needs ~60 s of decline; comparing with
    /// the power the GPU reached after the last verified recovery catches it after ~5 W. Requires the GPU to stay busy and
    /// power-capped (0x4, so a lighter workload does not count) and the SoC not to be heating up (not a thermal response).
    /// </summary>
    static string? BudgetDrop(DateTime now, IReadOnlyList<SustainedSample> window, Classification classification, DateTime? lastWrite, double? reference)
    {
        if (reference is null || lastWrite is not DateTime lw || now - lw < TimeSpan.FromSeconds(45)) return null;
        if (classification.Kind is Bottleneck.Thermal or Bottleneck.ConfiguredCap or Bottleneck.OemQuietMode or Bottleneck.Idle or Bottleneck.UnconfirmedPlatformLimit) return null;
        var recent = window.Where(x => now - x.Time <= TimeSpan.FromSeconds(20)).ToList();
        if (recent.Count < 4 || !recent.All(x => x.Busy && x.GpuW is not null)) return null;
        if (recent.Count(x => x.HasReason(ThrottleClassifier.SwPowerCap)) < recent.Count * 0.7) return null;
        double avg = recent.Average(x => x.GpuW!.Value);
        if (avg > reference * (1 - 0.10)) return null;
        var minute = window.Where(x => now - x.Time <= TimeSpan.FromSeconds(60)).ToList();
        if (ThrottleClassifier.Slope(minute, x => x.SocTempC) is double heat && heat > 0.02) return null;
        return $"GPU {avg:0} W is {1 - avg / reference:P0} below the {reference:0} W reached after the last re-send, still power-capped and not heating: the platform budget is shrinking again.";
    }

    public RecoveryVerdict Verify(IReadOnlyList<SustainedSample> before, IReadOnlyList<SustainedSample> after, double? previous)
    {
        var busy = after.Where(x => x.Busy).ToList();
        if (busy.Count < Math.Max(3, after.Count / 2))
            return new(null, "GPU load stopped during verification; recovery not judged.");
        before = before.Where(x => x.Busy).ToArray();
        double preGpuW = before.Where(x => x.GpuW is not null).Select(x => x.GpuW!.Value).DefaultIfEmpty().Average();
        double preReliability = before.Count == 0 ? 0 : before.Count(x => x.HasReason(ThrottleClassifier.Reliability)) / (double)before.Count;
        var tail = busy.Skip(busy.Count / 2).ToList();
        double post = tail.Where(x => x.GpuW is not null).Select(x => x.GpuW!.Value).DefaultIfEmpty().Average();
        double rel = busy.Count(x => x.HasReason(ThrottleClassifier.Reliability)) / (double)busy.Count;
        // Recovered = clearly more power than before (+4 W, above sample noise), or back at the power the last verified
        // recovery reached (an early trigger starts only ~10 % below it), or the 0x400 limit cleared.
        bool powerUp = post >= preGpuW + 4 || (previous is double reference && post >= reference * 0.95 && post > preGpuW);
        bool limitCleared = preReliability >= 0.6 && rel <= 0.2;
        bool recovered = powerUp || limitCleared;
        return new(recovered, $"{(recovered ? "Recovered" : "no recovery")}: GPU {preGpuW:0} → {post:0} W, 0x400 {preReliability:P0} → {rel:P0}.", post);
    }
}
