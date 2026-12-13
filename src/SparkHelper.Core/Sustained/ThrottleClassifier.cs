namespace SparkHelper.Core.Sustained;

public enum Bottleneck
{
    /// <summary>Not enough samples, or the GPU is not busy.</summary>
    Idle,
    /// <summary>GPU busy with no limit reason: clocks are where the driver wants them.</summary>
    Unconstrained,
    /// <summary>
    /// Normal SoC power sharing: the GPU is at its share of the platform budget (NVML SwPowerCap, 0x4). A steady ~50 W GPU
    /// reading under full load is this state, not a fault.
    /// </summary>
    PowerShare,
    /// <summary>
    /// The GPU's power share is falling while busy and getting cooler: the platform power-policy decline is in progress
    /// (HP N1X: the SoC PL1 ramps down ~0.1 W/s after the last thermal-profile write; issue #1521).
    /// </summary>
    PolicyDecline,
    /// <summary>
    /// The GPU is held by the platform limit NVML reports as clock-event 0x400 ("Reliability") while busy and not hot.
    /// On the HP N1X this is the floor after the decline (GPU ~23-28 W). Inferred from NVML; PL1 itself is not readable.
    /// </summary>
    PlatformLimit,
    /// <summary>Thermal: SoC at or above the thermal guard, or NVML thermal slowdown reasons.</summary>
    Thermal,
    /// <summary>A GPU clock cap configured in the profile is holding clocks.</summary>
    ConfiguredCap,
    /// <summary>HP Cool/Quiet fan mode: power-limited tables (P8 ~800 MHz).</summary>
    OemQuietMode,
    /// <summary>A reported limit lacks the OEM-specific evidence needed for recovery.</summary>
    UnconfirmedPlatformLimit,
}

public sealed record Classification(Bottleneck Kind, string Explanation, double? GpuSlopeWPerS = null, double? Reliability = null);

/// <summary>
/// Classifies what limits the GPU from a window of samples. It only uses readings that exist (NVML clock-event reasons,
/// GPU power/clock/utilisation, ACPI SoC temperature) and labels inferences as such.
/// </summary>
public static class ThrottleClassifier
{
    public const ulong SwPowerCap = 0x4, HwSlowdown = 0x8, SwThermal = 0x20, HwThermal = 0x40, Reliability = 0x400;
    public const double ThermalC = 95;

    public static Classification Classify(IReadOnlyList<SustainedSample> window, uint? capMhz = null, string? powerLimitedPreset = null)
    {
        var busy = window.Where(s => s.Busy).ToList();
        if (busy.Count < 3 || busy.Count < window.Count / 2)
            return new(Bottleneck.Idle, "Recent samples show too little sustained GPU load to identify a limit (busy threshold: 70% utilisation).");

        double Frac(ulong bit) => busy.Count(s => s.HasReason(bit)) / (double)busy.Count;
        double rel = Frac(Reliability), pcap = Frac(SwPowerCap), therm = Frac(SwThermal | HwThermal | HwSlowdown);
        var temps = busy.Where(s => s.SocTempC is not null).Select(s => s.SocTempC!.Value).ToList();
        double? temp = temps.Count > 0 ? temps.Max() : null;
        double? slope = Slope(busy, s => s.GpuW), tslope = Slope(busy, s => s.SocTempC);
        double gpuW = busy.Where(s => s.GpuW is not null).Select(s => s.GpuW!.Value).DefaultIfEmpty().Average();
        double mhz = busy.Where(s => s.GpuMhz is not null).Select(s => (double)s.GpuMhz!.Value).DefaultIfEmpty().Average();

        if (powerLimitedPreset is not null && busy.Count(s => s.PState == 8) > busy.Count / 2)
            return new(Bottleneck.OemQuietMode, $"{powerLimitedPreset} is a power-limited table (GPU P8, {mhz:0} MHz).", slope, rel);
        if (temp >= ThermalC || therm >= 0.3)
            return new(Bottleneck.Thermal, $"Thermal: SoC {temp:0} °C{(therm >= 0.3 ? ", NVML thermal slowdown" : "")}. Let the firmware cool it.", slope, rel);
        var last30 = busy.Where(x => window[^1].Time - x.Time <= TimeSpan.FromSeconds(30)).ToList();
        if (capMhz is uint cap and > 0)
        {
            // A driver cap is a ceiling. Intermittent lower clocks can pull the mean below the cap even when it binds.
            var clocks = last30.Where(s => s.GpuMhz is > 0).Select(s => s.GpuMhz!.Value).Order().ToArray();
            if (clocks.Length >= 3)
            {
                uint upperQuartile = clocks[(clocks.Length - 1) * 3 / 4];
                if (Math.Abs((double)upperQuartile - cap) <= Math.Max(60, cap * 0.05))
                    return new(Bottleneck.ConfiguredCap, $"Recent busy GPU clocks reach {upperQuartile} MHz near the profile cap of {cap} MHz.", slope, rel);
            }
        }
        // The last 30 s can identify the floor before it dominates the full classification window.
        bool floorNow = last30.Count >= 5 && Span(last30) >= TimeSpan.FromSeconds(20) &&
                        last30.Count(x => x.HasReason(Reliability)) >= last30.Count * 0.8;
        if (rel >= 0.6 || floorNow)
            return new(Bottleneck.PlatformLimit,
                $"Platform power-policy limit: NVML reason 0x400 in {rel:P0} of busy samples, GPU {gpuW:0} W at {mhz:0} MHz, SoC {temp:0} °C. The platform limit is inferred from telemetry.", slope, rel);
        // ≥60 s of busy samples falling ≥0.03 W/s while the SoC is not heating up: the budget, not heat, is shrinking.
        // Power-capped (0x4) too: a GPU whose workload got lighter also draws less, but is then not at its power limit.
        var tail = busy.Where(x => busy[^1].Time - x.Time <= TimeSpan.FromSeconds(20)).ToList();
        bool cappedNow = tail.Count > 0 && tail.Count(x => x.HasReason(SwPowerCap)) >= tail.Count * 0.7;
        if (slope <= -0.03 && Span(busy) >= TimeSpan.FromSeconds(60) && (tslope ?? 0) <= 0.02 && pcap >= 0.5 && cappedNow)
            return new(Bottleneck.PolicyDecline,
                $"GPU power falling {slope:0.00} W/s at full load while the SoC is not heating: platform power-policy decline in progress.", slope, rel);
        if (pcap >= 0.5)
            return new(Bottleneck.PowerShare, $"Normal SoC power sharing: GPU at its share of the platform budget ({gpuW:0} W, {mhz:0} MHz).", slope, rel);
        return new(Bottleneck.Unconstrained, $"No limit reported: GPU {gpuW:0} W at {mhz:0} MHz.", slope, rel);
    }

    static TimeSpan Span(IReadOnlyList<SustainedSample> s) => s.Count < 2 ? TimeSpan.Zero : s[^1].Time - s[0].Time;

    /// <summary>Least-squares slope per second; null with fewer than 5 points or under 30 s.</summary>
    public static double? Slope(IReadOnlyList<SustainedSample> s, Func<SustainedSample, double?> f)
    {
        var pts = s.Where(x => f(x) is not null).Select(x => ((x.Time - s[0].Time).TotalSeconds, f(x)!.Value)).ToList();
        if (pts.Count < 5 || pts[^1].Item1 - pts[0].Item1 < 30) return null;
        double mx = pts.Average(p => p.Item1), my = pts.Average(p => p.Item2);
        double num = pts.Sum(p => (p.Item1 - mx) * (p.Item2 - my)), den = pts.Sum(p => (p.Item1 - mx) * (p.Item1 - mx));
        return den == 0 ? null : num / den;
    }
}
