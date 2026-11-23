using SparkHelper.Core.Config;
using SparkHelper.Core.Tuning;
using Xunit;

namespace SparkHelper.Tests;

public class UndervoltProbeTests
{
    /// <summary>The probe answers measured on the N1X, driver 621.24 (read-only), as the verdict sees them.</summary>
    static List<ProbeResult> N1xProbes() =>
    [
        new("NVAPI", "GPU_GetPstates20 v3/v2", 0, "OK", "base-voltage (core voltage offset) entries: 0; P0 graphics editable=True, offset range 0..0 MHz; global editable=True"),
        new("NVAPI", "GPU_ClkVfPointsGetInfo v1", 0, "OK", "127 curve points in mask"),
        new("NVAPI", "GPU_ClkVfPointsGetStatus v1", 0, "OK", "127 points"),
        new("NVAPI", "GPU_ClkVfPointsGetControl v1", 0, "OK", "per-point offsets present (non-zero: 0)"),
        new("NVML", "nvmlDeviceGetGpcClkMinMaxVfOffset", 3, "not supported", "–"),
        new("NVML", "nvmlDeviceGetClockOffsets (graphics, P0)", 0, "OK", "current 0 MHz, range 0..0 MHz"),
    ];

    static readonly List<VfPoint> Curve = [new(0, 208, 450), new(1, 669, 640), new(2, 1774, 700), new(3, 2002, 765), new(4, 2548, 1075)];

    [Fact]
    public void N1xIsLockedByDriver()
    {
        var (support, verdict, _) = UndervoltProbe.Judge(N1xProbes(), Curve);
        Assert.Equal(UndervoltSupport.LockedByDriver, support);
        Assert.Contains("0..0", verdict);
    }

    [Fact]
    public void BaseVoltageEntryMakesItPossible()
    {
        var p = N1xProbes();
        p[0] = p[0] with { Finding = "base-voltage (core voltage offset) entries: 1; P0 graphics editable=True, offset range -1000..1000 MHz" };
        Assert.Equal(UndervoltSupport.Possible, UndervoltProbe.Judge(p, Curve).Item1);
    }

    [Fact]
    public void NoInterfacesIsNotSupported() =>
        Assert.Equal(UndervoltSupport.NotSupported, UndervoltProbe.Judge([new("NVAPI", "GPU_GetPstates20 v3/v2", -104, "not supported", "–")], []).Item1);

    [Fact]
    public void CurveVoltageIsTheLowestPointReachingTheClock()
    {
        Assert.Equal(700, UndervoltProbe.CurveVoltageFor(Curve, 1700));
        Assert.Equal(765, UndervoltProbe.CurveVoltageFor(Curve, 1995));
        Assert.Null(UndervoltProbe.CurveVoltageFor(Curve, 3000));
    }

    [Fact]
    public void LockedBackendNeverClaimsAnApply()
    {
        var b = new NvidiaUndervoltBackend(new UndervoltReport("621.24", 0x1B0, N1xProbes(), Curve, 725, UndervoltSupport.LockedByDriver, "locked", "cap"));
        Assert.False(b.Apply(-25).Applied);
        Assert.True(b.Reset().Applied);
        Assert.Equal(0, b.Reset().ReadbackMv);
    }

    [Fact]
    public void SettingsNeverApproveOrAutoApplyByDefault()
    {
        var s = new AppConfig().Undervolt;
        Assert.False(s.WritesApproved);
        Assert.Equal(0, s.RequestedOffsetMv);
        Assert.Equal(new[] { 0, -12.5, -25, -37.5, -50 }, UndervoltSettings.Steps);
    }
}

/// <summary>Mock backend: simulated driver for the experiment runner only (never reported as a measurement).</summary>
sealed class MockBackend : IUndervoltBackend
{
    public UndervoltSupport Support { get; init; } = UndervoltSupport.Possible;
    public string Explanation => "mock";
    public double Current;
    public int Resets;
    public Func<double, double?> Readback = mv => mv;
    public UndervoltApply Apply(double mv) { Current = mv; return new(true, Readback(mv), "ok"); }
    public UndervoltApply Reset() { Current = 0; Resets++; return new(true, 0, "stock"); }
}

public class UndervoltExperimentTests
{
    static StepMeasurement Ok(double mv, double tput = 75) => new(mv, mv, 800 + mv, 50 + mv / 10, 1700, 88, tput, true, true, false, 80);

    [Fact]
    public void AllStepsPassThenStockIsRestored()
    {
        var b = new MockBackend();
        var r = UndervoltExperiment.Run(b, mv => Ok(mv));
        Assert.Equal(5, r.Count);
        Assert.All(r, x => Assert.Equal(StepOutcome.Passed, x.Outcome));
        Assert.Equal(0, b.Current);
        Assert.True(b.Resets >= 1);
    }

    [Fact]
    public void WrongResultsStopTheRunAndReset()
    {
        var b = new MockBackend();
        var r = UndervoltExperiment.Run(b, mv => mv <= -37.5 ? Ok(mv) with { ResultsCorrect = false } : Ok(mv));
        Assert.Equal(StepOutcome.WrongResults, r[^1].Outcome);
        Assert.Equal(-37.5, r[^1].OffsetMv);
        Assert.Equal(0, b.Current);
    }

    [Theory]
    [InlineData("cuda")]
    [InlineData("reset")]
    [InlineData("thermal")]
    public void FaultsStopTheRun(string fault)
    {
        var b = new MockBackend();
        var r = UndervoltExperiment.Run(b, mv => mv != -25 ? Ok(mv) : fault switch
        {
            "cuda" => Ok(mv) with { CudaOk = false },
            "reset" => Ok(mv) with { DriverReset = true },
            _ => Ok(mv) with { SocC = 97 },
        });
        Assert.Equal(-25, r[^1].OffsetMv);
        Assert.NotEqual(StepOutcome.Passed, r[^1].Outcome);
        Assert.Equal(0, b.Current);
    }

    [Fact]
    public void AcceptedButNotAppliedIsNotSuccess()
    {
        var b = new MockBackend { Readback = _ => 0 };   // driver "accepts" but nothing changes
        var r = UndervoltExperiment.Run(b, mv => Ok(mv));
        Assert.Equal(StepOutcome.ReadbackMismatch, r[^1].Outcome);
        Assert.Equal(-12.5, r[^1].OffsetMv);
    }

    [Fact]
    public void ThroughputLossStopsTheRun()
    {
        var r = UndervoltExperiment.Run(new MockBackend(), mv => Ok(mv, mv <= -25 ? 70 : 75));
        Assert.Equal(StepOutcome.Throttled, r[^1].Outcome);
    }

    [Fact]
    public void LockedDriverRunsNothing()
    {
        var b = new MockBackend { Support = UndervoltSupport.LockedByDriver };
        int measured = 0;
        var r = UndervoltExperiment.Run(b, mv => { measured++; return Ok(mv); });
        Assert.Single(r);
        Assert.Equal(StepOutcome.NotApplied, r[0].Outcome);
        Assert.Equal(0, measured);
    }
}
