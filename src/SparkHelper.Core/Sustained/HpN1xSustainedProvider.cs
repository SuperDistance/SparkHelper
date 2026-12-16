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
        PlateauDrop(window[^1].Time, window, classification, lastWrite) ??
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

    // Measured 2026-11-26: an 8 % power drop came with only ~2 % less SM clock (2,366 → 2,307 MHz).
    const double PlateauDropW = 0.08, PlateauDropMhz = 0.02;
    static readonly TimeSpan Segment = TimeSpan.FromSeconds(20), BoostSkip = TimeSpan.FromSeconds(40), RunGap = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The decline in workloads that never show the 0x4 power-cap reason (LLM decode reports 0x1). Measured on 2026-11-26
    /// (four-chat greedy LLM decode): ~51 W / 2,370 MHz for 2–4.5 min, then power and SM clock fall together while the
    /// SoC cools, and 0x400 shows up only near 42 W, ~1.5 min in. The references are the best 20-s medians of power and of
    /// clock in the window (the controller passes up to 5 min since the last write), leaving out the first 40 s of a load,
    /// whose turbo boost (~64 W) is not the sustained budget. It triggers when the last 20 s are ≥ 8 % below in power and
    /// ≥ 2 % below in clock: a lighter workload lowers power but not the clock, which is why the clock has to fall too.
    /// Requires a busy GPU and a SoC that is not heating.
    /// </summary>
    internal static string? PlateauDrop(DateTime now, IReadOnlyList<SustainedSample> window, Classification classification, DateTime? lastWrite)
    {
        if (lastWrite is DateTime lw && now - lw < TimeSpan.FromSeconds(45)) return null;
        if (classification.Kind is Bottleneck.Thermal or Bottleneck.ConfiguredCap or Bottleneck.OemQuietMode or Bottleneck.Idle or Bottleneck.UnconfirmedPlatformLimit) return null;
        var interior = Interior(window);
        bool Usable(int i) => interior[i] && window[i].GpuW is not null && window[i].GpuMhz is > 0;
        var busy = Enumerable.Range(0, window.Count).Where(Usable).Select(i => window[i]).ToList();
        if (busy.Count < 15 || busy[^1].Time - busy[0].Time < TimeSpan.FromSeconds(45)) return null;
        var recentIdx = Enumerable.Range(0, window.Count).Where(i => now - window[i].Time <= Segment).ToList();
        var recentAll = recentIdx.Select(i => window[i]).ToList();
        var recent = recentIdx.Where(Usable).Select(i => window[i]).ToList();
        if (recent.Count < 5 || recent.Count < recentAll.Count * 0.8) return null;

        // The load started inside the window: after ≥ 15 s without a busy sample (or idle from the window start).
        DateTime? runStart = busy[0].Time - window[0].Time > RunGap ? busy[0].Time : null;
        for (int i = 1; i < busy.Count; i++) if (busy[i].Time - busy[i - 1].Time > RunGap) runStart = busy[i].Time;
        // Without a visible load start, the window may begin inside the turbo: skip its first 40 s as well, except when it
        // begins at a re-send, whose recovered power is exactly the reference wanted.
        bool startsAtWrite = lastWrite is DateTime w0 && window[0].Time - w0 <= RunGap;
        DateTime? from = runStart is DateTime rs ? rs + BoostSkip : startsAtWrite ? null : window[0].Time + BoostSkip;
        var steady = from is DateTime f ? busy.Where(x => x.Time >= f).ToList() : busy;

        double peakW = 0, peakMhz = 0;
        foreach (var b in steady)
        {
            var seg = steady.Where(x => x.Time <= b.Time && b.Time - x.Time < Segment).ToList();
            if (seg.Count < 5) continue;
            peakW = Math.Max(peakW, Median(seg.Select(x => x.GpuW!.Value)));
            peakMhz = Math.Max(peakMhz, Median(seg.Select(x => (double)x.GpuMhz!.Value)));
        }
        if (peakW <= 0) return null;
        double recentW = Median(recent.Select(x => x.GpuW!.Value)), recentMhz = Median(recent.Select(x => (double)x.GpuMhz!.Value));
        if (recentW > peakW * (1 - PlateauDropW) || recentMhz > peakMhz * (1 - PlateauDropMhz)) return null;
        var minute = window.Where(x => now - x.Time <= TimeSpan.FromSeconds(60)).ToList();
        if (ThrottleClassifier.Slope(minute, x => x.SocTempC) is double heat && heat > 0.02) return null;
        return $"GPU {recentW:0} W at {recentMhz:0} MHz is {1 - recentW / peakW:P0} below the {peakW:0} W / {peakMhz:0} MHz plateau, busy and not heating: the platform budget is shrinking.";
    }

    /// <summary>
    /// Busy samples whose neighbours are busy too. A bursty load (16K LLM prefill benchmark, 2026-11-26: ~7 s per prompt,
    /// ~3 s idle between prompts) gives a 65–72 W turbo spike as the first busy sample of each prompt and a ramp-down as
    /// the last. At 2-s sampling these edges are a third of the busy samples, so medians and averages over all busy
    /// samples alias with the prompt cycle: a "67 W plateau" appeared while every prompt really ran at a flat ~60 W.
    /// For a continuous load this drops only the first sample after an idle stretch.
    /// </summary>
    internal static bool[] Interior(IReadOnlyList<SustainedSample> xs)
    {
        var r = new bool[xs.Count];
        for (int i = 0; i < xs.Count; i++)
            r[i] = xs[i].Busy && i > 0 && xs[i - 1].Busy && (i == xs.Count - 1 || xs[i + 1].Busy);
        return r;
    }

    static List<SustainedSample> InteriorOf(IReadOnlyList<SustainedSample> xs)
    {
        var m = Interior(xs);
        return Enumerable.Range(0, xs.Count).Where(i => m[i]).Select(i => xs[i]).ToList();
    }

    static double Median(IEnumerable<double> values)
    {
        var v = values.Order().ToArray();
        return v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2;
    }

    /// <summary>GPU watts that count as an unlimited share on this laptop: busy medians run 50–53 W, the 0x400 floor 23–40 W.</summary>
    const double HealthyGpuW = 45;

    public RecoveryVerdict Verify(IReadOnlyList<SustainedSample> before, IReadOnlyList<SustainedSample> after, double? previous)
    {
        var busy = after.Where(x => x.Busy).ToList();
        if (busy.Count < Math.Max(3, after.Count / 2))
            return new(null, "GPU load stopped during verification; recovery not judged.");
        // Compare steady samples only: prompt-start spikes and ramp-downs are not the budget (see Interior).
        var steadyAfter = InteriorOf(after);
        var steadyBefore = InteriorOf(before);
        if (steadyAfter.Count < 3 || steadyBefore.Count < 3)
            return new(null, "GPU load too bursty to judge (too few steady samples); recovery not judged.");
        before = steadyBefore;
        double preGpuW = before.Where(x => x.GpuW is not null).Select(x => x.GpuW!.Value).DefaultIfEmpty().Average();
        double preReliability = before.Count == 0 ? 0 : before.Count(x => x.HasReason(ThrottleClassifier.Reliability)) / (double)before.Count;
        var tail = steadyAfter.Skip(steadyAfter.Count / 2).ToList();
        double post = tail.Where(x => x.GpuW is not null).Select(x => x.GpuW!.Value).DefaultIfEmpty().Average();
        double rel = steadyAfter.Count(x => x.HasReason(ThrottleClassifier.Reliability)) / (double)steadyAfter.Count;
        string numbers = $"GPU {preGpuW:0} → {post:0} W, 0x400 {preReliability:P0} → {rel:P0}";
        // Recovered = clearly more power than before (+4 W, above sample noise), or back at the power the last verified
        // recovery reached (an early trigger starts only ~10 % below it), or the 0x400 limit cleared or at least halved
        // without losing power (100 % → 29–30 % with +2 W was seen on 2026-12-07/08 and judged a failure).
        bool powerUp = post >= preGpuW + 4 || (previous is double reference && post >= reference * 0.95 && post > preGpuW);
        bool limitCleared = preReliability >= 0.6 && rel <= 0.2;
        bool limitHalved = preReliability >= 0.6 && rel <= preReliability * 0.5 && post >= preGpuW;
        bool recovered = powerUp || limitCleared || limitHalved;
        // Nothing to recover: the GPU already had a healthy share before the write and kept it. Not a failure. On
        // 2026-12-07/08 six such writes (47–57 W, 0x400 0 % → 0 %) were counted as failures and faulted the controller;
        // on 2026-12-09 three more did with the 0x400 bit set (46–49 W before and after, 100 % → 100 %): at that power
        // the bit is not the floor a re-send lifts (the floor is 23–40 W).
        if (!recovered && preGpuW >= HealthyGpuW && post >= preGpuW - 3)
            return new(null, $"Nothing to recover: {numbers} ({(preReliability < 0.2 ? "no platform limit before the write"
                : "0x400 was set, but the GPU already had a full share")}); not counted as a failure.", post, NothingToRecover: true);
        string verdict = recovered ? (powerUp || limitCleared ? "Recovered" : "Recovered (limit halved)") : "no recovery";
        return new(recovered, $"{verdict}: {numbers}.", post);
    }
}

/// <summary>
/// Hardware gate for any firmware write. Only the exact HP OmniBook X 14 (board 8F22) with a BIOS whose
/// <c>\_SB.WMID.STPS</c> handler was read from its DSDT is validated; everything else stays monitor-only.
/// </summary>
public static class HpN1xCompatibility
{
    /// <summary>
    /// Firmware whose DSDT STPS handler (WMI 0x4C write) was read and whose power-policy decline was reproduced on Windows:
    /// BIOS version → SHA-256 of its DSDT. F.06 (2026-10-15): test unit, decline reproduced 2026-11-22 (docs/SUSTAINED.md).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> ValidatedFirmware = new Dictionary<string, string>
    {
        ["F.06"] = "1b7cdbc1c80179f7",   // prefix of the DSDT SHA-256; see DsdtMatches
    };
    /// <summary>Reported by others with the same behaviour (NVIDIA/open-gpu-kernel-modules#1521: F.02, F.06; spark-dashboard: F.05), not checked here.</summary>
    public static readonly string[] ReportedBios = { "F.02", "F.05" };

    static bool DsdtMatches(string? sha, string expectedPrefix) => sha?.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) == true;

    public static Compatibility Evaluate(PlatformIdentity id)
    {
        if (HpOmniBookX14.Mismatch(id) is string mismatch)
            return new(CompatibilityLevel.Unsupported, mismatch + (mismatch.Contains(';') ? "." : "; monitor only."));
        if (!id.Has(HpThermalProfile.InterfaceId))
            return new(CompatibilityLevel.Unsupported, "HP BIOS WMI interface (root\\wmi hpqBIntM) not found; monitor only.");
        string bios = NormalizeBios(id.BiosVersion);
        if (ValidatedFirmware.TryGetValue(bios, out var dsdt))
            return DsdtMatches(id.DsdtSha256, dsdt)
                ? new(CompatibilityLevel.Validated, $"HP OmniBook X 14 (8F22), BIOS {bios}, DSDT {id.DsdtSha256![..16]}: STPS path verified.")
                : new(CompatibilityLevel.UnverifiedFirmware, $"BIOS {bios} but a different DSDT ({id.DsdtSha256?[..Math.Min(16, id.DsdtSha256.Length)] ?? "unreadable"}); monitor only.");
        string note = ReportedBios.Contains(bios) ? " (reported to behave the same on Linux, not verified here)" : "";
        return new(CompatibilityLevel.UnverifiedFirmware, $"BIOS {id.BiosVersion ?? "unknown"} not verified{note}; monitor only.");
    }

    /// <summary>"F.05", "F.05 " or "HP F.05 (01/07/2026)" → "F.05".</summary>
    public static string NormalizeBios(string? bios)
    {
        if (string.IsNullOrWhiteSpace(bios)) return "";
        var m = System.Text.RegularExpressions.Regex.Match(bios, @"\b([A-Z])\.(\d{2})\b");
        return m.Success ? $"{m.Groups[1].Value}.{m.Groups[2].Value}" : bios.Trim();
    }
}
