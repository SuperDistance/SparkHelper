namespace SparkHelper.Core.Tuning;

/// <summary>
/// Persisted undervolt settings. Nothing is ever applied at startup: an undervolt is driver state that a reboot or
/// driver reset clears, and re-applying it automatically after a crash would defeat the recovery path.
/// </summary>
public sealed class UndervoltSettings
{
    /// <summary>The user approved the first hardware write for this machine (never set by default).</summary>
    public bool WritesApproved { get; set; }
    /// <summary>Last offset the user asked for, mV (≤ 0). Informational: it is not re-applied at startup.</summary>
    public double RequestedOffsetMv { get; set; }

    /// <summary>The experiment plan: baseline, then 12.5 mV steps to −50 mV.</summary>
    public static readonly double[] Steps = { 0, -12.5, -25, -37.5, -50 };
    public const double MaxUndervoltMv = -50;
}

/// <summary>What the driver did with an offset request; "applied" only after readback matched.</summary>
public sealed record UndervoltApply(bool Applied, double? ReadbackMv, string Message);

/// <summary>A GPU core-voltage control path. Every implementation must read back what it wrote.</summary>
public interface IUndervoltBackend
{
    UndervoltSupport Support { get; }
    string Explanation { get; }
    /// <summary>Snapped to the driver's resolution; must verify by readback. Negative = undervolt.</summary>
    UndervoltApply Apply(double offsetMv);
    /// <summary>Back to stock (0 offset), verified.</summary>
    UndervoltApply Reset();
}

/// <summary>
/// The NVIDIA N1X backend. The read-only probe decides; on driver 621.24 it reports no core-voltage domain and a 0..0
/// offset range on every interface, so there is deliberately no write code here: SparkHelper does not send undocumented
/// voltage writes to a driver that reports them as locked.
/// </summary>
public sealed class NvidiaUndervoltBackend(UndervoltReport report) : IUndervoltBackend
{
    public UndervoltSupport Support => report.Support == UndervoltSupport.Possible ? UndervoltSupport.LockedByDriver : report.Support;
    public string Explanation => report.Support == UndervoltSupport.Possible
        ? "The driver reports a non-zero range, but no write path has been validated for N1X yet; see docs/UNDERVOLT.md."
        : report.Verdict;
    public UndervoltApply Apply(double offsetMv) => new(false, null, $"Not applied: {Explanation}");
    public UndervoltApply Reset() => new(true, 0, "Stock: no offset was ever applied (the driver reports offsets as locked).");
}

public enum StepOutcome { Passed, NotApplied, ReadbackMismatch, CudaError, WrongResults, DriverReset, ThermalAnomaly, Throttled }

/// <summary>Measurements for one step of an undervolt experiment (filled by the caller's workload).</summary>
public sealed record StepMeasurement(
    double RequestedMv, double? ReadbackMv, double? CoreMv, double? GpuW, double? GpuMhz, double? SocC, double? Throughput,
    bool CudaOk, bool ResultsCorrect, bool DriverReset, double? GpuTempC);

public sealed record StepResult(double OffsetMv, StepOutcome Outcome, string Message, StepMeasurement? Measurement);

/// <summary>
/// Runs the step plan against a backend, stopping at the first problem and resetting to stock. Success needs more than
/// an accepted setting: readback within half a step, correct CUDA results, no driver reset, no thermal anomaly, and
/// throughput not below baseline by more than the tolerance at the same clocks. Testable with a mock backend.
/// </summary>
public static class UndervoltExperiment
{
    public const double ReadbackToleranceMv = 6.25;
    public const double ThermalAnomalyC = 95;
    public const double ThroughputTolerance = 0.02;

    public static List<StepResult> Run(IUndervoltBackend backend, Func<double, StepMeasurement> measure, IEnumerable<double>? steps = null)
    {
        var results = new List<StepResult>();
        if (backend.Support != UndervoltSupport.Possible)
        {
            results.Add(new(0, StepOutcome.NotApplied, backend.Explanation, null));
            return results;
        }
        StepMeasurement? baseline = null;
        try
        {
            foreach (double mv in steps ?? UndervoltSettings.Steps)
            {
                if (mv > 0 || mv < UndervoltSettings.MaxUndervoltMv) { results.Add(new(mv, StepOutcome.NotApplied, "outside 0..−50 mV", null)); break; }
                var apply = mv == 0 ? backend.Reset() : backend.Apply(mv);
                if (!apply.Applied) { results.Add(new(mv, StepOutcome.NotApplied, apply.Message, null)); break; }
                if (apply.ReadbackMv is not double rb || Math.Abs(rb - mv) > ReadbackToleranceMv)
                { results.Add(new(mv, StepOutcome.ReadbackMismatch, $"requested {mv} mV, driver reports {apply.ReadbackMv?.ToString() ?? "nothing"}", null)); break; }
                var m = measure(mv);
                var outcome = Judge(m, baseline);
                results.Add(new(mv, outcome, Describe(outcome, m, baseline), m));
                if (outcome != StepOutcome.Passed) break;
                baseline ??= m;
            }
        }
        finally { backend.Reset(); }
        return results;
    }

    public static StepOutcome Judge(StepMeasurement m, StepMeasurement? baseline)
    {
        if (m.DriverReset) return StepOutcome.DriverReset;
        if (!m.CudaOk) return StepOutcome.CudaError;
        if (!m.ResultsCorrect) return StepOutcome.WrongResults;
        if (m.SocC >= ThermalAnomalyC || m.GpuTempC >= ThermalAnomalyC) return StepOutcome.ThermalAnomaly;
        if (baseline?.Throughput is double bt && m.Throughput is double t && t < bt * (1 - ThroughputTolerance)) return StepOutcome.Throttled;
        return StepOutcome.Passed;
    }

    static string Describe(StepOutcome o, StepMeasurement m, StepMeasurement? b) => o switch
    {
        StepOutcome.Passed => $"ok: {m.CoreMv:0} mV, {m.GpuW:0.0} W, {m.GpuMhz:0} MHz, throughput {m.Throughput:0.0}" + (b?.GpuW is double bw && m.GpuW is double w ? $" ({w - bw:+0.0;-0.0} W vs baseline)" : ""),
        StepOutcome.CudaError => "CUDA reported an error: stopped and reset to stock",
        StepOutcome.WrongResults => "results differ from the reference: stopped and reset to stock",
        StepOutcome.DriverReset => "display driver reset: stopped and reset to stock",
        StepOutcome.ThermalAnomaly => $"temperature anomaly (SoC {m.SocC:0} °C / GPU {m.GpuTempC:0} °C): stopped",
        StepOutcome.Throttled => $"throughput {m.Throughput:0.0} below baseline {b?.Throughput:0.0}: no gain, stopped",
        _ => o.ToString(),
    };
}
