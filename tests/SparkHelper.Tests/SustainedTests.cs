using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Sustained;
using Xunit;

namespace SparkHelper.Tests;

/// <summary>Synthetic samples for unit tests only: never shown or reported as measurements.</summary>
static class Fake
{
    public static readonly DateTime T0 = new(2026, 11, 23, 12, 0, 0);
    public static SustainedSample S(double sec, double gpuW, ulong reasons = 0x4, double? soc = 80, bool? ac = true, uint util = 96, uint mhz = 1700, int pstate = 4) =>
        new(T0.AddSeconds(sec), ac, gpuW, mhz, util, 70, pstate, reasons, 10, 1, soc, soc is null ? null : @"\_TZ.TSOC");

    public static PlatformIdentity Omnibook(string bios = "F.06", string? dsdt = "1b7cdbc1c80179f7aa00", string arch = "Arm64", string board = "8F22") =>
        new("HP", "HP OmniBook X Laptop 14-ks000", board, bios, "Windows 11 build 28000", arch, "621.24", HpInterfaces, dsdt);

    public static readonly IReadOnlySet<string> HpInterfaces = new HashSet<string> { SparkHelper.Core.Platform.HpThermalProfile.InterfaceId };

    /// <summary>Another HP laptop with the same BIOS WMI class: nothing HP-specific was validated on it.</summary>
    public static PlatformIdentity OtherHp() => Omnibook() with { Model = "HP EliteBook X G1a 14", Board = "8D7C", Architecture = "X64", DsdtSha256 = null };

    /// <summary>A laptop from another maker, with no firmware interface SparkHelper knows.</summary>
    public static PlatformIdentity OtherMaker() =>
        new("Micro-Star", "Prestige N16", "MS-15P1", "E15P1.104", "Windows 11 build 28000", "Arm64", "621.24", SparkHelper.Core.Platform.FirmwareInterfaces.None);
}

sealed class FakeReasserter : IProfileReasserter
{
    public int Starts;
    public string? LastProviderId;
    public bool Accept = true, Ok = true, Respond = true;
    public string? FailMessage;
    public ReassertTicket Start(string providerId, string reason, DateTime now) { LastProviderId = providerId; Starts++; return new(Accept, Accept ? "ok" : "refused", now, $"id{Starts}"); }
    public ReassertOutcome? Poll(ReassertTicket ticket, DateTime now) => Respond ? new(Ok, Ok ? "Re-sent" : FailMessage ?? "HP BIOS returned 1", now) : null;
}

public class SustainedSettingsTests
{
    [Fact]
    public void DefaultsAreMonitorOnlyAndDryRun()
    {
        var s = new AppConfig().Sustained;
        Assert.Equal(SustainedMode.MonitorOnly, s.Mode);
        Assert.True(s.DryRun);
        Assert.False(s.ExperimentalApproved);
        Assert.False(s.Normalized().WritesEnabled);
    }

    [Fact]
    public void NormalizeClampsEveryGuardAndForcesDryRunWithoutApproval()
    {
        var s = new SustainedSettings { Mode = SustainedMode.Experimental, DryRun = false, MinIntervalSec = 1, SuspendC = 120, WarnC = 200, ResumeC = 99, MaxFailures = 99, MaxWritesPerHour = 1000, SampleSec = 0 }.Normalized();
        Assert.True(s.DryRun);
        Assert.False(s.WritesEnabled);
        Assert.Equal(30, s.MinIntervalSec);
        Assert.Equal(95, s.SuspendC);
        Assert.Equal(95, s.WarnC);
        Assert.Equal(90, s.ResumeC);
        Assert.Equal(5, s.MaxFailures);
        Assert.Equal(60, s.MaxWritesPerHour);
        Assert.Equal(2, s.SampleSec);
    }

    [Fact]
    public void WritesNeedExperimentalModeApprovalAndDryRunOff()
    {
        Assert.True(new SustainedSettings { Mode = SustainedMode.Experimental, ExperimentalApproved = true, DryRun = false }.Normalized().WritesEnabled);
        Assert.False(new SustainedSettings { Mode = SustainedMode.OemPerformance, ExperimentalApproved = true, DryRun = false }.Normalized().WritesEnabled);
        Assert.False(new SustainedSettings { Mode = SustainedMode.Experimental, ExperimentalApproved = true, DryRun = true }.Normalized().WritesEnabled);
    }

    [Fact]
    public void ConfigRoundTripsAndMigratesMissingSection()
    {
        var back = AppConfig.FromJson(new AppConfig { Sustained = new() { Mode = SustainedMode.Experimental, MinIntervalSec = 120 } }.ToJson());
        Assert.Equal(SustainedMode.Experimental, back.Sustained.Mode);
        Assert.Equal(120, back.Sustained.MinIntervalSec);
        var old = AppConfig.FromJson("""{"CurrentMode":"Efficient","Sustained":null}""");
        Assert.True(AppConfig.Migrate(old, () => new OriginalSettings()));
        Assert.NotNull(old.Sustained);
        Assert.Equal(SustainedMode.MonitorOnly, old.Sustained.Mode);
    }
}

public class CompatibilityTests
{
    [Fact]
    public void ExactModelBiosAndDsdtIsValidated() => Assert.Equal(CompatibilityLevel.Validated, HpN1xCompatibility.Evaluate(Fake.Omnibook()).Level);

    [Theory]
    [InlineData("F.06", "deadbeef00000000", CompatibilityLevel.UnverifiedFirmware)]   // same BIOS label, different ACPI code
    [InlineData("F.06", null, CompatibilityLevel.UnverifiedFirmware)]
    [InlineData("F.05", "1b7cdbc1c80179f7", CompatibilityLevel.UnverifiedFirmware)]
    [InlineData("F.07", "1b7cdbc1c80179f7", CompatibilityLevel.UnverifiedFirmware)]
    public void OtherFirmwareStaysMonitorOnly(string bios, string? dsdt, CompatibilityLevel want)
    {
        var c = HpN1xCompatibility.Evaluate(Fake.Omnibook(bios, dsdt));
        Assert.Equal(want, c.Level);
        Assert.False(c.ControlAllowed);
    }

    [Fact]
    public void OtherHardwareIsUnsupported()
    {
        Assert.Equal(CompatibilityLevel.Unsupported, HpN1xCompatibility.Evaluate(Fake.Omnibook(board: "8F23")).Level);
        Assert.Equal(CompatibilityLevel.Unsupported, HpN1xCompatibility.Evaluate(Fake.Omnibook(arch: "X64")).Level);
        Assert.Equal(CompatibilityLevel.Unsupported, HpN1xCompatibility.Evaluate(Fake.Omnibook() with { Manufacturer = "Micro-Star", Model = "Prestige N16" }).Level);
        Assert.Equal(CompatibilityLevel.Unsupported, HpN1xCompatibility.Evaluate(Fake.Omnibook() with { Interfaces = SparkHelper.Core.Platform.FirmwareInterfaces.None }).Level);
    }

    [Theory]
    [InlineData("F.06", "F.06")]
    [InlineData(" F.06 ", "F.06")]
    [InlineData("HP F.06 (10/15/2026)", "F.06")]
    [InlineData(null, "")]
    public void BiosVersionIsNormalized(string? raw, string want) => Assert.Equal(want, HpN1xCompatibility.NormalizeBios(raw));
}

public class NvpcfTests
{
    [Fact]
    public void HealthFromPnpFacts()
    {
        Assert.Equal(NvpcfState.Healthy, NvpcfHealth.Evaluate(new(true, "OK", 0, "32.0.16.1679", "2026-08-30", true, "Running", "Manual")).State);
        Assert.Equal(NvpcfState.DriverStopped, NvpcfHealth.Evaluate(new(true, "OK", 0, "32.0.16.1679", null, true, "Stopped", "Manual")).State);
        Assert.Equal(NvpcfState.DeviceProblem, NvpcfHealth.Evaluate(new(true, "Error", 28, null, null, null, null, null)).State);
        Assert.Equal(NvpcfState.NotPresent, NvpcfHealth.Evaluate(new(false, null, null, null, null, null, null, null)).State);
        Assert.Equal(NvpcfState.Unknown, NvpcfHealth.Evaluate(new(true, null, null, null, null, null, null, null)).State);
    }
}

public class TelemetryTests
{
    [Fact]
    public void SocTempPrefersTsocAndRejectsImplausibleValues()
    {
        Assert.Equal((77.0, @"\_TZ.TSOC"), new HpN1xSustainedProvider().SocTemperature(new Dictionary<string, double> { [@"\_TZ.TZ01"] = 76, [@"\_TZ.TSOC"] = 77 }));
        Assert.Equal((null, null), new HpN1xSustainedProvider().SocTemperature(new Dictionary<string, double> { [@"\_TZ.TSOC"] = -273 }));
        Assert.Equal((null, null), new HpN1xSustainedProvider().SocTemperature(new Dictionary<string, double>()));
    }

    [Fact]
    public void PowerLimitsAndFanAreNeverEstimated()
    {
        var s = Fake.S(0, 50);
        Assert.Null(s.Pl1W); Assert.Null(s.Pl2W); Assert.Null(s.FanRpm);
        Assert.Equal(61, s.MeasuredSocW);   // CPU 10 + GPU 50 + NPU 1: consumption, labelled as such
        Assert.Null((s with { CpuW = null }).MeasuredSocW);
    }

    [Fact]
    public void CsvRowLeavesUnavailableFieldsEmpty()
    {
        string row = SustainedRecorder.Row(Fake.S(0, 50) with { CpuW = null, SocTempC = null });
        var f = row.Split(',');
        Assert.Equal(SustainedRecorder.CsvHeader.Split(',').Length, f.Length);
        Assert.Equal("", f[8]);    // cpu_w
        Assert.Equal("", f[10]);   // measured_soc_w
        Assert.Equal("", f[12]);   // pl1_w
        Assert.Equal("0x4", f[7]);
    }
}

public class ClassifierTests
{
    static List<SustainedSample> Run(int n, Func<int, SustainedSample> f) => Enumerable.Range(0, n).Select(f).ToList();

    [Fact]
    public void IdleWhenGpuNotBusy() => Assert.Equal(Bottleneck.Idle, ThrottleClassifier.Classify(Run(20, i => Fake.S(i * 2, 5, 0x1, util: 3))).Kind);

    [Fact]
    public void SteadyFiftyWattsIsNormalPowerSharing() =>
        Assert.Equal(Bottleneck.PowerShare, ThrottleClassifier.Classify(Run(60, i => Fake.S(i * 2, 50 + (i % 3 - 1) * 0.5))).Kind);

    [Fact]
    public void FallingPowerWhileCoolingIsPolicyDecline()
    {
        // Shape measured on the HP N1X on Windows: ~0.09 W/s down with SwPowerCap while the SoC cools.
        var c = ThrottleClassifier.Classify(Run(45, i => Fake.S(i * 2, 57 - 0.09 * i * 2, soc: 82 - 0.05 * i)));
        Assert.Equal(Bottleneck.PolicyDecline, c.Kind);
        Assert.True(c.GpuSlopeWPerS < -0.05);
    }

    [Fact]
    public void LighterWorkloadIsNotPolicyDecline() =>
        Assert.NotEqual(Bottleneck.PolicyDecline, ThrottleClassifier.Classify(Run(45, i => Fake.S(i * 2, 57 - 0.09 * i * 2, reasons: 0x0, soc: 82 - 0.05 * i))).Kind);

    [Fact]
    public void FallingPowerWhileHeatingIsNotPolicyDecline() =>
        Assert.NotEqual(Bottleneck.PolicyDecline, ThrottleClassifier.Classify(Run(45, i => Fake.S(i * 2, 57 - 0.09 * i * 2, soc: 70 + 0.3 * i))).Kind);

    [Fact]
    public void ReliabilityFloorIsPlatformLimit() =>
        Assert.Equal(Bottleneck.PlatformLimit, ThrottleClassifier.Classify(Run(30, i => Fake.S(i * 2, 27.7, 0x400, soc: 62, mhz: 1040))).Kind);

    [Fact]
    public void HotSocIsThermalEvenWithReliability() =>
        Assert.Equal(Bottleneck.Thermal, ThrottleClassifier.Classify(Run(30, i => Fake.S(i * 2, 30, 0x400, soc: 97))).Kind);

    [Fact]
    public void ConfiguredCapIsRecognized() =>
        Assert.Equal(Bottleneck.ConfiguredCap, ThrottleClassifier.Classify(Run(30, i => Fake.S(i * 2, 35, 0x2, mhz: 1500)), capMhz: 1500).Kind);

    [Fact]
    public void SavedCapBelowMeasuredClockDoesNotMaskTheObservedLimit() =>
        Assert.Equal(Bottleneck.PowerShare, ThrottleClassifier.Classify(Run(30, i => Fake.S(i * 2, 40, 0x4, mhz: 1912)), capMhz: 1500).Kind);

    [Fact]
    public void CoolFanModeClampIsOemQuietMode() =>
        Assert.Equal(Bottleneck.OemQuietMode, ThrottleClassifier.Classify(Run(30, i => Fake.S(i * 2, 7, 0x400, mhz: 800, pstate: 8)), powerLimitedPreset: "HP Cool").Kind);

    [Fact]
    public void NoReasonIsUnconstrained() =>
        Assert.Equal(Bottleneck.Unconstrained, ThrottleClassifier.Classify(Run(30, i => Fake.S(i * 2, 40, 0x0, mhz: 2400))).Kind);
}

public class ControllerTests
{
    // 60 writes/h: pacing (3600 / cap) then equals the 60 s minimum interval most tests are written for.
    static SustainedSettings Live => new() { Mode = SustainedMode.Experimental, ExperimentalApproved = true, DryRun = false, MinIntervalSec = 60, TriggerHoldSec = 20, VerifySec = 20, MaxWritesPerHour = 60, KeepAlive = false };
    static readonly SustainedSupport Ok = new(new HpN1xSustainedProvider(), new(CompatibilityLevel.Validated, "test"));

    /// <summary>The charger pause at the rate that was the default before it became opt-in.</summary>
    static SustainedSettings PauseOn(SustainedSettings s) { s.ChargerPauseW = SustainedController.ChargerBusyW; return s; }

    static (SustainedController C, FakeReasserter W) Make(SustainedSettings? s = null, Compatibility? compat = null)
    {
        var w = new FakeReasserter();
        var settings = s ?? Live;
        var support = Ok with { Compatibility = compat ?? Ok.Compatibility };
        return (new SustainedController(w, () => settings, () => support), w);
    }

    /// <summary>Feeds samples every 2 s from <paramref name="from"/> (inclusive) to <paramref name="to"/> (exclusive).</summary>
    static void Feed(SustainedController c, double from, double to, Func<double, SustainedSample> f) { for (double t = from; t < to; t += 2) c.Observe(f(t)); }
    static SustainedSample Floor(double t) => Fake.S(t, 27.7, 0x400, soc: 62, mhz: 1040);
    static SustainedSample Full(double t) => Fake.S(t, 52, 0x4, soc: 75, mhz: 1750);

    [Fact]
    public void MonitorOnlyNeverWrites()
    {
        var (c, w) = Make(new SustainedSettings());
        Feed(c, 0, 600, Floor);
        Assert.Equal(0, w.Starts);
        Assert.Equal(ControllerState.Monitoring, c.State);
        Assert.Equal(Bottleneck.PlatformLimit, c.LastClassification!.Kind);
    }

    [Fact]
    public void WithoutApprovalTheDecisionIsOnlyLoggedAndRateLimited()
    {
        var (c, w) = Make(new SustainedSettings { Mode = SustainedMode.Experimental, DryRun = false });
        Feed(c, 0, 200, Floor);
        Assert.Equal(0, w.Starts);
        Assert.InRange(c.DryRunDecisions, 2, 4);   // first after the 10 s hold, then at most once per 60 s
        Assert.Contains(c.Events, e => e.Kind == "dry-run");
    }

    [Fact]
    public void SteadyPowerSharingIsNeverTouched()
    {
        var (c, w) = Make();
        Feed(c, 0, 900, Full);
        Assert.Equal(0, w.Starts);
        Assert.Equal(ControllerState.Armed, c.State);
    }

    [Fact]
    public void FloorTriggersOneVerifiedRecoveryThenCooldown()
    {
        var (c, w) = Make();
        Feed(c, 0, 26, Floor);   // limit seen from the 3rd sample (4 s) + 20 s hold → write at 24 s
        Assert.Equal(1, w.Starts);
        Assert.Equal(ControllerState.Recovering, c.State);
        Feed(c, 26, 50, Full);   // platform back at full budget
        Assert.Equal(1, c.Successes);
        Assert.Equal(ControllerState.Cooldown, c.State);
        Feed(c, 50, 400, Full);  // recovered and steady: nothing more to do
        Assert.Equal(1, w.Starts);
        Assert.Equal(ControllerState.Armed, c.State);
    }

    [Fact]
    public void WritesRespectTheMinimumInterval()
    {
        var (c, w) = Make();
        Feed(c, 0, 26, Floor);
        Feed(c, 26, 50, Full);
        Feed(c, 50, 70, Floor);           // floor again 26 s after the write
        Assert.Equal(1, w.Starts);
        Feed(c, 70, 150, Floor);         // second write ~104 s; a third could only follow at ≥164 s
        Assert.Equal(2, w.Starts);
        var writes = c.Events.Where(e => e.Kind == "write").Select(e => e.Time).ToList();
        Assert.True(writes[1] - writes[0] >= TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void RepeatedFailedRecoveriesFaultUntilAcknowledged()
    {
        var (c, w) = Make();
        Feed(c, 0, 500, Floor);   // writes do nothing: the floor stays
        Assert.Equal(3, w.Starts);
        Assert.Equal(ControllerState.Fault, c.State);
        Feed(c, 500, 800, Floor);
        Assert.Equal(3, w.Starts);
        c.Acknowledge(Fake.T0.AddSeconds(800));
        Assert.Equal(ControllerState.Monitoring, c.State);
        Feed(c, 800, 830, Floor);         // 30 s revalidation first
        Assert.Equal(3, w.Starts);
        Feed(c, 830, 900, Floor);
        Assert.Equal(4, w.Starts);
    }

    static SustainedSample Idle(double t) => Fake.S(t, 3, 0x400, soc: 50, util: 0, mhz: 400, pstate: 8);

    [Fact]
    public void NoRecoveryFaultReArmsAfterTheGpuIsIdle()
    {
        var (c, w) = Make();
        Feed(c, 0, 500, Floor);                 // the deeper floor: re-sends cannot lift it
        Assert.Equal(ControllerState.Fault, c.State);
        Feed(c, 500, 700, Idle);
        Feed(c, 700, 720, Floor);               // load came back before 5 idle minutes: the idle clock restarts
        Feed(c, 720, 1010, Idle);               // 290 s idle
        Assert.Equal(ControllerState.Fault, c.State);
        Feed(c, 1010, 1030, Idle);
        Assert.Equal(ControllerState.Monitoring, c.State);
        Assert.Equal(1, c.AutoRearms);
        Assert.Equal(0, c.ConsecutiveFailures);
        Assert.Equal(3, w.Starts);
        Feed(c, 1030, 1120, Floor);             // the decline again after the idle period: it acts again
        Assert.Equal(4, w.Starts);
    }

    [Fact]
    public void WriteErrorFaultWaitsForTheUser()
    {
        var (c, w) = Make();
        w.Ok = false;
        Feed(c, 0, 400, Floor);
        Assert.Equal(ControllerState.Fault, c.State);
        Feed(c, 400, 2000, Idle);
        Assert.Equal(ControllerState.Fault, c.State);
        Assert.Equal(0, c.AutoRearms);
    }

    [Fact]
    public void AutoRearmCanBeTurnedOff()
    {
        var s = Live; s.AutoRearmIdleMin = 0;
        var (c, _) = Make(s);
        Feed(c, 0, 500, Floor);
        Feed(c, 500, 2000, Idle);
        Assert.Equal(ControllerState.Fault, c.State);
        Assert.Equal(0, new SustainedSettings { AutoRearmIdleMin = -3 }.Normalized().AutoRearmIdleMin);
        Assert.Equal(2, new SustainedSettings { AutoRearmIdleMin = 1 }.Normalized().AutoRearmIdleMin);
    }

    [Fact]
    public void FirmwareErrorCountsAsFailure()
    {
        var (c, w) = Make();
        w.Ok = false;
        Feed(c, 0, 30, Floor);
        Assert.Equal(1, c.TotalFailures);
        Assert.Contains("firmware write failed", c.LastRecovery!.Message);
    }

    [Fact]
    public void HelperThatNeverAnswersTimesOut()
    {
        var (c, w) = Make();
        w.Respond = false;
        Feed(c, 0, 100, Floor);
        Assert.Equal(1, c.TotalFailures);
        Assert.Contains("did not report", c.LastRecovery!.Message);
    }

    [Fact]
    public void LoadStoppingDuringVerificationIsInconclusive()
    {
        var (c, w) = Make();
        Feed(c, 0, 26, Floor);
        Feed(c, 26, 60, t => Fake.S(t, 5, 0x1, util: 2));
        Assert.Equal(0, c.TotalFailures);
        Assert.Equal(0, c.Successes);
        Assert.Contains(c.Events, e => e.Kind == "inconclusive");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void NoWritesUnlessAcIsConfirmed(bool? ac)
    {
        var (c, w) = Make();
        Feed(c, 0, 300, t => Floor(t) with { OnAc = ac });
        Assert.Equal(0, w.Starts);
        Assert.Contains(ac is null ? "unknown" : "battery", c.StateReason);
    }

    [Fact]
    public void NoWritesWithoutSocTemperature()
    {
        var (c, w) = Make();
        Feed(c, 0, 300, t => Floor(t) with { SocTempC = null });
        Assert.Equal(0, w.Starts);
        Assert.Contains("temperature unavailable", c.StateReason);
    }

    [Fact]
    public void UnvalidatedHardwareNeverWrites()
    {
        var (c, w) = Make(compat: new(CompatibilityLevel.UnverifiedFirmware, "BIOS F.07 not verified"));
        Feed(c, 0, 300, Floor);
        Assert.Equal(0, w.Starts);
    }

    [Fact]
    public void ThermalHoldNeedsSixtySecondsBelowResumeTemperature()
    {
        var (c, w) = Make();
        Feed(c, 0, 20, t => Floor(t) with { SocTempC = 93 });
        Assert.Equal(ControllerState.ThermalHold, c.State);
        Feed(c, 20, 60, t => Floor(t) with { SocTempC = 88 });   // below suspend but above resume: still held
        Assert.Equal(ControllerState.ThermalHold, c.State);
        Feed(c, 60, 110, t => Floor(t) with { SocTempC = 80 });  // 50 s below 85 °C
        Assert.Equal(ControllerState.ThermalHold, c.State);
        Assert.Equal(0, w.Starts);
        Feed(c, 110, 150, t => Floor(t) with { SocTempC = 80 });
        Assert.NotEqual(ControllerState.ThermalHold, c.State);
        Assert.Equal(1, w.Starts);
        Assert.True(c.TempWarning is false);
    }

    [Fact]
    public void WarningIsRaisedOncePerEpisodeWithHysteresis()
    {
        var (c, _) = Make();
        Feed(c, 0, 40, t => Full(t) with { SocTempC = 89 });
        Feed(c, 40, 60, t => Full(t) with { SocTempC = 87 });   // hovering just below: same episode
        Feed(c, 60, 80, t => Full(t) with { SocTempC = 89 });
        Assert.Single(c.Events, e => e.Kind == "warning");
        Feed(c, 80, 100, t => Full(t) with { SocTempC = 84 });  // 3 °C below: episode over
        Assert.False(c.TempWarning);
        Feed(c, 100, 120, t => Full(t) with { SocTempC = 89 });  // a new episode 2 min after the first: shown, not logged again
        Assert.True(c.TempWarning);
        Assert.Single(c.Events, e => e.Kind == "warning");
        Feed(c, 120, 700, t => Full(t) with { SocTempC = 84 });
        Feed(c, 700, 720, t => Full(t) with { SocTempC = 89 });  // more than WarnRepeatMin later: logged
        Assert.Equal(2, c.Events.Count(e => e.Kind == "warning"));
    }

    [Fact]
    public void BudgetDropAfterRecoveryTriggersEarly()
    {
        var (c, w) = Make();
        Feed(c, 0, 26, Floor);
        Feed(c, 26, 100, Full);                                   // recovered at 52 W: the reference
        Feed(c, 100, 140, t => Fake.S(t, 45, 0x4, soc: 75));     // 13 % below, still power-capped, not heating
        Assert.Equal(2, w.Starts);
        Assert.Contains(c.Events, e => e.Kind == "write" && e.Message.Contains("below the 52 W"));
    }

    [Fact]
    public void EarlyTriggerRecoveryBackToReferenceCountsAsSuccess()
    {
        // Measured case: early trigger at 50 W, back to 57 W (+14 %) was wrongly judged a failure by a +15 % rule.
        var (c, w) = Make();
        Feed(c, 0, 26, Floor);
        Feed(c, 26, 100, t => Fake.S(t, 57, 0x4, soc: 80));
        Feed(c, 100, 140, t => Fake.S(t, 50, 0x4, soc: 80));
        Feed(c, 140, 180, t => Fake.S(t, 57, 0x4, soc: 80));
        Assert.Equal(2, w.Starts);
        Assert.Equal(2, c.Successes);
        Assert.Equal(0, c.TotalFailures);
    }

    /// <summary>Shape of the 2026-11-26 decode run: turbo, noisy ~52 W plateau, then power and clock fall together (reason 0x1).</summary>
    static SustainedSample Decode(double t, double declineFrom = double.MaxValue)
    {
        double noise = (t % 6 == 0 ? 1.5 : t % 6 == 2 ? -1.5 : 0), d = Math.Max(0, t - declineFrom);
        if (t < 20) return Fake.S(t, 64, 0x1, soc: 78, util: 95, mhz: 2470, pstate: 0);
        return Fake.S(t, 52 + noise - 0.09 * d, 0x1, soc: 82 - 0.05 * Math.Min(d, 100), util: 95, mhz: (uint)(2380 + noise * 10 - 4.2 * d), pstate: 0);
    }

    [Fact]
    public void DecodeDeclineWithoutPowerCapReasonTriggersEarly()
    {
        var s = Live; s.TriggerHoldSec = 10;     // the default
        var (c, w) = Make(s);
        Feed(c, 0, 240, t => Decode(t, 240));
        Assert.Equal(0, w.Starts);                        // turbo and noisy plateau: nothing to do
        double? first = null;
        for (double t = 240; t < 400 && first is null; t += 2) { c.Observe(Decode(t, 240)); if (w.Starts > 0) first = t; }
        Assert.NotNull(first);
        // ~6 W into the decline (measured: 0x400 alone fired only at ~40 W, ~1.5 min later); this shape never shows 0x400.
        Assert.True(52 - 0.09 * (first!.Value - 240) >= 45, $"triggered at {first} s");
        Assert.Contains(c.Events, e => e.Kind == "write" && e.Message.Contains("plateau"));
    }

    static SustainedSettings KeepAliveOn { get { var s = Live; s.KeepAlive = true; return s; } }

    [Fact]
    public void KeepAliveResendsOnThePacedIntervalWhileLoaded()
    {
        var (c, w) = Make(KeepAliveOn);
        Feed(c, 0, 26, Floor);                 // reactive write, then a verified recovery
        Feed(c, 26, 400, Full);                // still loaded, no decline visible yet
        var writes = c.Events.Where(e => e.Kind == "write").Select(e => e.Time).ToList();
        Assert.True(writes.Count >= 5, $"{writes.Count} writes");
        Assert.All(writes.Zip(writes.Skip(1)), p => Assert.True(p.Second - p.First >= TimeSpan.FromSeconds(60)));
        Assert.Contains(c.Events, e => e.Kind == "write" && e.Message.Contains("keep-alive"));
        Assert.Contains(c.Events, e => e.Kind == "held");   // no change at full power is not a failure
        Assert.Equal(0, c.TotalFailures);
        Assert.NotEqual(ControllerState.Fault, c.State);
    }

    [Fact]
    public void KeepAliveStopsWhenTheLoadEndsAndNeedsANewRecovery()
    {
        var (c, w) = Make(KeepAliveOn);
        Feed(c, 0, 26, Floor);
        Feed(c, 26, 60, Full);
        int afterRecovery = w.Starts;
        Feed(c, 60, 120, Idle);                // load ended
        Feed(c, 120, 400, Full);               // a new load at full power: nothing to keep alive yet
        Assert.Equal(afterRecovery, w.Starts);
    }

    [Fact]
    public void KeepAliveNeverStartsWithoutARecovery()
    {
        var (c, w) = Make(KeepAliveOn);
        Feed(c, 0, 900, Full);
        Assert.Equal(0, w.Starts);
    }

    [Fact]
    public void KeepAliveIsOnByDefaultAndRateIsClamped()
    {
        Assert.True(new SustainedSettings().KeepAlive);
        Assert.Equal(60, new SustainedSettings { MaxWritesPerHour = 500 }.Normalized().MaxWritesPerHour);
    }

    [Fact]
    public void WritesAreSpreadEvenlyUnderTheHourlyCap()
    {
        Assert.Equal(120, new SustainedSettings { MaxWritesPerHour = 30, MinIntervalSec = 60 }.PacedIntervalSec);
        Assert.Equal(90, new SustainedSettings { MaxWritesPerHour = 60, MinIntervalSec = 90 }.PacedIntervalSec);
        var s = Live; s.MaxWritesPerHour = 30;
        var (c, w) = Make(s);
        Feed(c, 0, 3600, Floor);              // a floor that keeps coming back
        var writes = c.Events.Where(e => e.Kind == "write").Select(e => e.Time).ToList();
        Assert.All(writes.Zip(writes.Skip(1)), p => Assert.True(p.Second - p.First >= TimeSpan.FromSeconds(120)));
        Assert.DoesNotContain(c.Events, e => e.Message.Contains("hourly write limit"));
    }

    [Fact]
    public void SlowDeclineIsMeasuredAgainstThePlateauBeforeTheWindow()
    {
        // 4 min plateau, then a decline of 0.05 W/s with the clock falling ~2 % per 8 % power: the 2-min classification
        // window alone would slide its reference down with the decline.
        var s = Live; s.TriggerHoldSec = 10;
        var (c, w) = Make(s);
        SustainedSample Slow(double t)
        {
            double d = Math.Max(0, t - 240), noise = (t % 6 == 0 ? 1 : t % 6 == 2 ? -1 : 0);
            if (t < 20) return Fake.S(t, 64, 0x1, soc: 78, util: 95, mhz: 2470, pstate: 0);
            return Fake.S(t, 52 + noise - 0.05 * d, 0x1, soc: 82 - 0.03 * Math.Min(d, 100), util: 95, mhz: (uint)(2370 + noise * 8 - 1.2 * d), pstate: 0);
        }
        double? first = null;
        for (double t = 0; t < 600 && first is null; t += 2) { c.Observe(Slow(t)); if (w.Starts > 0) first = t; }
        Assert.NotNull(first);
        Assert.True(first > 240);
        Assert.True(52 - 0.05 * (first!.Value - 240) >= 46, $"triggered at {first} s");
    }

    [Fact]
    public void SteadyNoisyDecodePlateauNeverTriggers()
    {
        var (c, w) = Make();
        Feed(c, 0, 1200, t => Decode(t));
        Assert.Equal(0, w.Starts);
    }

    /// <summary>
    /// Shape of a 16K LLM prefill benchmark (2026-11-26): ~7.2 s per prompt, ~3 s idle, a 10.4-s cycle that drifts against the
    /// 2-s sampling. The first busy sample is a ~70 W spike, the last a ~50 W ramp-down; the prompt itself runs a flat 60 W.
    /// </summary>
    static SustainedSample Prefill(double t, double steadyW = 60)
    {
        double phase = t % 10.4;
        if (phase >= 7.2) return Fake.S(t, 2, 0x400, soc: 77, util: 0, mhz: 669, pstate: 8);
        if (phase < 1.2) return Fake.S(t, 70, 0x4, soc: 77, util: 96, mhz: 1910, pstate: 0);
        if (phase >= 6.0) return Fake.S(t, 50, 0x400, soc: 77, util: 72, mhz: 2080, pstate: 0);
        return Fake.S(t, steadyW + (t % 4 == 0 ? 1 : -1), 0x1, soc: 77, util: 96, mhz: 1970, pstate: 0);
    }

    [Fact]
    public void BurstyPrefillAtFlatPowerNeverTriggers()
    {
        var s = Live; s.TriggerHoldSec = 10;
        var (c, w) = Make(s);
        Feed(c, 0, 1800, t => Prefill(t));
        Assert.Equal(0, w.Starts);
        Assert.Equal(0, c.TotalFailures);
    }

    [Fact]
    public void WriteWithNothingToRecoverIsNotAFailure()
    {
        // 2026-12-07 04:29: "no recovery: GPU 51 → 55 W, 0x400 0% → 0%" was the third failure and faulted the controller.
        var p = new HpN1xSustainedProvider();
        var before = Enumerable.Range(0, 8).Select(i => Fake.S(2 * i, 51)).ToList();
        var after = Enumerable.Range(0, 11).Select(i => Fake.S(20 + 2 * i, 53)).ToList();
        var v = p.Verify(before, after, null);
        Assert.Null(v.Recovered);
        Assert.Contains("Nothing to recover", v.Message);
    }

    [Fact]
    public void WriteAtAFullShareWithTheLimitBitSetIsNotAFailure()
    {
        // 2026-12-09 08:54–08:59: "no recovery: GPU 47 → 49 W, 0x400 100% → 100%" and two more like it faulted the
        // controller. At 46–49 W the bit is not the floor a re-send lifts.
        var p = new HpN1xSustainedProvider();
        var before = Enumerable.Range(0, 8).Select(i => Fake.S(2 * i, 47, reasons: 0x400, mhz: 2290)).ToList();
        var after = Enumerable.Range(0, 11).Select(i => Fake.S(20 + 2 * i, 49, reasons: 0x400, mhz: 2290)).ToList();
        var v = p.Verify(before, after, null);
        Assert.Null(v.Recovered);
        Assert.True(v.NothingToRecover);
        Assert.Contains("already had a full share", v.Message);
        // Losing power after the write is still a failure, at any starting power.
        var worse = Enumerable.Range(0, 11).Select(i => Fake.S(20 + 2 * i, 41, reasons: 0x400, mhz: 2290)).ToList();
        Assert.False(p.Verify(before, worse, null).Recovered);
    }

    [Fact]
    public void LowPowerWithoutTheLimitBitStillCountsAsAFailure()
    {
        // A floor below the healthy share is still something a re-send should have lifted.
        var p = new HpN1xSustainedProvider();
        var before = Enumerable.Range(0, 8).Select(i => Fake.S(2 * i, 30)).ToList();
        var after = Enumerable.Range(0, 11).Select(i => Fake.S(20 + 2 * i, 31)).ToList();
        Assert.False(p.Verify(before, after, null).Recovered);
    }

    [Fact]
    public void HalvingTheLimitWithoutLosingPowerIsARecovery()
    {
        // 2026-12-08 22:47: "GPU 36 → 38 W, 0x400 100% → 29%" was judged a failure.
        var p = new HpN1xSustainedProvider();
        var before = Enumerable.Range(0, 8).Select(i => Fake.S(2 * i, 36, 0x400)).ToList();
        var after = Enumerable.Range(0, 10).Select(i => Fake.S(20 + 2 * i, 38, i % 10 < 3 ? 0x400ul : 0x4ul)).ToList();
        var v = p.Verify(before, after, null);
        Assert.True(v.Recovered);
        Assert.Contains("limit halved", v.Message);
        // 100 % → 70 % is not enough.
        var weak = Enumerable.Range(0, 10).Select(i => Fake.S(20 + 2 * i, 38, i % 10 < 7 ? 0x400ul : 0x4ul)).ToList();
        Assert.False(p.Verify(before, weak, null).Recovered);
    }

    [Fact]
    public void NoRecoveryFaultReArmsUnderAContinuousLoadWithADoublingWait()
    {
        // 2026-12-07 17:25 → 12-08 01:35: faulted for 8 h because an agent never let the GPU idle for 5 min.
        var (c, w) = Make();
        Feed(c, 0, 500, Floor);
        Assert.Equal(ControllerState.Fault, c.State);
        var firstFault = c.Events.Last(e => e.Kind == "fault").Time;
        double f1 = (firstFault - Fake.T0).TotalSeconds;
        Feed(c, 500, f1 + 20 * 60 - 4, Floor);
        Assert.Equal(ControllerState.Fault, c.State);          // not before 20 min
        Feed(c, f1 + 20 * 60 - 4, f1 + 20 * 60 + 4, Floor);
        Assert.Equal(1, c.AutoRearms);
        Assert.Contains("next wait 40 min", c.Events.Last(e => e.Kind == "rearm").Message);
        Assert.Equal(3, w.Starts);
        // It tries again, faults again after three more writes, and now waits 40 min.
        Feed(c, f1 + 20 * 60 + 4, f1 + 20 * 60 + 600, Floor);
        Assert.Equal(6, w.Starts);
        Assert.Equal(ControllerState.Fault, c.State);
        double f2 = (c.Events.Last(e => e.Kind == "fault").Time - Fake.T0).TotalSeconds;
        Feed(c, f1 + 20 * 60 + 600, f2 + 40 * 60 - 4, Floor);
        Assert.Equal(ControllerState.Fault, c.State);
        Assert.Equal(1, c.AutoRearms);
        Feed(c, f2 + 40 * 60 - 4, f2 + 40 * 60 + 4, Floor);
        Assert.Equal(2, c.AutoRearms);
    }

    [Fact]
    public void BusyReArmCanBeTurnedOff()
    {
        var s = Live; s.AutoRearmBusyMin = 0;
        var (c, _) = Make(s);
        Feed(c, 0, 4000, Floor);
        Assert.Equal(ControllerState.Fault, c.State);
        Assert.Equal(0, c.AutoRearms);
        Assert.Equal(0, new SustainedSettings { AutoRearmBusyMin = -1 }.Normalized().AutoRearmBusyMin);
        Assert.Equal(5, new SustainedSettings { AutoRearmBusyMin = 2 }.Normalized().AutoRearmBusyMin);
    }

    [Fact]
    public void BurstyLoadIsNotJudgedAFailedRecovery()
    {
        var p = new HpN1xSustainedProvider();
        // Before: spikes at the prompt starts; after: ramps. The steady prompt power is 60 W on both sides.
        var before = Enumerable.Range(0, 10).Select(i => Prefill(100 + 2 * i)).ToList();
        var after = Enumerable.Range(0, 10).Select(i => Prefill(124 + 2 * i)).ToList();
        var v = p.Verify(before, after, null);
        Assert.NotEqual(false, v.Recovered);
    }

    [Fact]
    public void InteriorDropsTheEdgesOfEachBusyStretch()
    {
        var xs = new[] { Fake.S(0, 2, util: 0), Fake.S(2, 70), Fake.S(4, 60), Fake.S(6, 60), Fake.S(8, 50), Fake.S(10, 2, util: 0), Fake.S(12, 70), Fake.S(14, 60) };
        Assert.Equal(new[] { false, false, true, true, false, false, false, true }, HpN1xSustainedProvider.Interior(xs));
    }

    [Fact]
    public void FloorWhileTheBatteryChargesHardIsNotReSent()
    {
        // 2026-11-27: back on AC after two hours on battery, 35 W into the pack, game GPU at 9–20 W with 0x400.
        var on = Live; on.ChargerPauseW = SustainedController.ChargerBusyW;
        var (c, w) = Make(on);
        Feed(c, 0, 300, t => Floor(t) with { BatteryChargeW = 35 });
        Assert.Equal(0, w.Starts);
        Assert.Equal(0, c.TotalFailures);
        Assert.Contains("charger at its limit", c.StateReason);
        // Once charging tapers (and the 3-min hold after the last busy sample ends), the floor handling resumes.
        Feed(c, 300, 600, t => Floor(t) with { BatteryChargeW = 4 });
        Assert.True(w.Starts >= 1);
    }

    [Fact]
    public void ChargingDoesNotPauseReSendsByDefault()
    {
        Assert.Equal(0, new SustainedSettings().ChargerPauseW);
        Assert.Equal(0, Live.Normalized().ChargerPauseW);
        var (c, w) = Make();
        Feed(c, 0, 300, t => Floor(t) with { BatteryChargeW = 35 });
        Assert.True(w.Starts >= 1);
    }

    [Fact]
    public void ChargingLimitCanBeRaised()
    {
        var s = Live; s.ChargerPauseW = 40;
        var (below, w1) = Make(s);
        Feed(below, 0, 300, t => Floor(t) with { BatteryChargeW = 35 });
        Assert.True(w1.Starts >= 1);
        var (above, w2) = Make(s);
        Feed(above, 0, 300, t => Floor(t) with { BatteryChargeW = 45 });
        Assert.Equal(0, w2.Starts);
        Assert.Contains("charging below 40 W", above.StateReason);
    }

    [Fact]
    public void AMaxedOutChargerPausesReSendsOnlyWhileTheChargerPauseIsOn()
    {
        var s = Live; s.ChargerPauseW = 10;
        var (c, w) = Make(s);
        Feed(c, 0, 120, t => Floor(t) with { BatteryChargeW = 0, BatteryDischargeW = 12 });
        Assert.Equal(0, w.Starts);
        Assert.Contains("charger at its limit", c.StateReason);
        Assert.Contains("--charger 0", c.StateReason);

        // Off (the default): the battery helping out on AC is no reason to wait.
        var (off, w2) = Make();
        Feed(off, 0, 300, t => Floor(t) with { BatteryChargeW = 0, BatteryDischargeW = 12 });
        Assert.True(w2.Starts >= 1);
        Assert.DoesNotContain("charger at its limit", off.StateReason);
    }

    [Fact]
    public void TurningTheChargerPauseOffEndsAPauseAtOnce()
    {
        var s = Live; s.ChargerPauseW = 10;
        var (c, w) = Make(s);
        Feed(c, 0, 60, t => Floor(t) with { BatteryChargeW = 0, BatteryDischargeW = 12 });
        Assert.Contains("charger at its limit", c.StateReason);
        s.ChargerPauseW = 0;
        Feed(c, 60, 64, t => Floor(t) with { BatteryChargeW = 0, BatteryDischargeW = 12 });
        Assert.DoesNotContain("charger at its limit", c.StateReason);
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(0, 0)]
    [InlineData(-5, 0)]
    [InlineData(3, 5)]
    [InlineData(500, 100)]
    public void ChargingLimitIsClamped(double asked, double used)
    {
        var s = Live; s.ChargerPauseW = asked;
        Assert.Equal(used, s.Normalized().ChargerPauseW);
    }

    [Fact]
    public void KeepAliveStopsWhileTheChargerFeedsTheBattery()
    {
        var (c, w) = Make(PauseOn(KeepAliveOn));
        Feed(c, 0, 26, Floor);
        Feed(c, 26, 120, Full);                                            // recovered, keep-alive armed
        int writes = w.Starts;
        Feed(c, 120, 600, t => Full(t) with { BatteryChargeW = 15 });      // the charger has no room for more draw
        Assert.Equal(writes, w.Starts);
    }

    [Fact]
    public void BatteryLosingChargeOnAcMeansTheChargerIsMaxedOut()
    {
        var (c, w) = Make(PauseOn(Live));
        // 2026-11-27 between the cut-outs: "charging" 0–25 W, yet the pack lost ~450 mWh in 90 s.
        Feed(c, 0, 60, t => Idle(t) with { BatteryChargeW = 2, BatteryMwh = 45400 - 5 * t });
        Feed(c, 60, 200, t => Floor(t) with { BatteryChargeW = 2, BatteryMwh = 45400 - 5 * t });
        Assert.Equal(0, w.Starts);
        Assert.Contains("maxed out", c.StateReason);
        var (c2, w2) = Make(PauseOn(Live));
        Feed(c2, 0, 60, t => Floor(t) with { BatteryChargeW = 0, BatteryDischargeW = 12 });
        Assert.Equal(0, w2.Starts);
    }

    [Fact]
    public void GaugeReSyncIsReportedAsAStepNotAsADischargeRate()
    {
        // 2026-12-09 16:48: the gauge held 77,734 mWh all day, then showed 73,444 in the next sample. The log said
        // "lost 4290 mWh in 88 s" (175 W). The hold is right (the pack had been discharging); the rate was not.
        var (c, w) = Make(PauseOn(Live));
        Feed(c, 0, 60, t => Idle(t) with { BatteryChargeW = 0, BatteryDischargeW = 0, BatteryMwh = 77734 });
        Feed(c, 60, 64, t => Floor(t) with { BatteryChargeW = 0, BatteryDischargeW = 0, BatteryMwh = 73444 });
        Assert.Contains("one step", c.StateReason);
        Assert.DoesNotContain(" s on AC", c.StateReason);
        Feed(c, 64, 120, t => Floor(t) with { BatteryChargeW = 0, BatteryDischargeW = 0, BatteryMwh = 73444 });
        Assert.Equal(0, w.Starts);
    }

    [Fact]
    public void FullBatteryLeavesRoomForReSends()
    {
        var (c, w) = Make();
        Feed(c, 0, 26, t => Floor(t) with { BatteryChargeW = 0.5, BatteryDischargeW = 0, BatteryMwh = 76000 });
        Assert.Equal(1, w.Starts);
    }

    [Fact]
    public void ChargerCuttingOutAfterAReSendStopsWrites()
    {
        var (c, w) = Make();
        Feed(c, 0, 26, Floor);                                   // re-send, then recovered
        Feed(c, 26, 60, Full);
        int writes = w.Starts;
        Feed(c, 60, 66, t => Full(t) with { OnAc = false });      // charger cuts out 34 s after the recovery
        Feed(c, 66, 900, Floor);                                  // back on AC, at the floor
        Assert.Equal(writes, w.Starts);
        Assert.Contains("charger unstable", c.StateReason);
        Assert.Contains(c.Events, e => e.Kind == "warning" && e.Message.Contains("Charger cut out"));
        Feed(c, 900, 1900, Floor);                                // 30 min later the hold ends
        Assert.True(w.Starts > writes);
    }

    [Fact]
    public void OneUnplugLongAfterAWriteDoesNotHold()
    {
        var (c, w) = Make();
        Feed(c, 0, 300, Full);
        Feed(c, 300, 310, t => Full(t) with { OnAc = false });
        Feed(c, 310, 360, Floor);
        Assert.Equal(1, w.Starts);
    }

    [Fact]
    public void ChargingDoesNotBlockAnOrdinaryDecline()
    {
        var (c, w) = Make();
        Feed(c, 0, 26, t => Floor(t) with { BatteryChargeW = 5 });
        Assert.Equal(1, w.Starts);
    }

    [Fact]
    public void LighterWorkloadAfterRecoveryIsNotABudgetDrop()
    {
        var (c, w) = Make();
        Feed(c, 0, 26, Floor);
        Feed(c, 26, 100, Full);
        Feed(c, 100, 300, t => Fake.S(t, 40, 0x0, soc: 72, mhz: 2400));   // less work: no power cap reason
        Assert.Equal(1, w.Starts);
    }

    [Fact]
    public void OldTriggerHoldDefaultIsMigrated()
    {
        var c = AppConfig.FromJson("""{"ConfigVersion":8,"Sustained":{"TriggerHoldSec":20},"Originals":{}}""");
        Assert.True(AppConfig.Migrate(c, () => new OriginalSettings()));
        Assert.Equal(10, c.Sustained.TriggerHoldSec);
    }

    [Fact]
    public void TelemetryGapForcesRevalidation()
    {
        var (c, w) = Make();
        Feed(c, 0, 10, Full);
        Feed(c, 100, 120, Floor);   // 90 s gap (sleep / hung sensor)
        Assert.Equal(0, w.Starts);
        Assert.Contains("revalidating", c.StateReason);
    }

    [Fact]
    public void EmergencyStopDisablesWritesImmediately()
    {
        var (c, w) = Make();
        Feed(c, 0, 10, Floor);
        c.EmergencyStop(Fake.T0.AddSeconds(10));
        Feed(c, 10, 400, Floor);
        Assert.Equal(0, w.Starts);
        Assert.Equal(ControllerState.Disabled, c.State);
    }

    [Fact]
    public void ResumeFromSleepRevalidatesForSixtySeconds()
    {
        var (c, w) = Make();
        Feed(c, 0, 10, Full);
        c.OnResume(Fake.T0.AddSeconds(12));
        Feed(c, 12, 60, Floor);
        Assert.Equal(0, w.Starts);
        Feed(c, 60, 100, Floor);
        Assert.Equal(1, w.Starts);
    }

    [Fact]
    public void HourlyCapLimitsWrites()
    {
        var s = Live; s.MaxWritesPerHour = 2; s.MaxFailures = 5;
        var (c, w) = Make(s);
        // Each write "recovers" briefly then floors again.
        for (int k = 0; k < 6; k++) { Feed(c, k * 120, k * 120 + 60, Floor); Feed(c, k * 120 + 60, k * 120 + 120, Full); }
        Assert.Equal(1, w.Starts);   // 2/h is paced to one write per 30 min, so the cap itself is never reached
        Feed(c, 720, 3700, Floor);
        Assert.True(w.Starts <= 3);
    }
}

public class ReassertGateTests
{
    static AppConfig Cfg(bool live = true, FirmwareThermal? fan = FirmwareThermal.Performance)
    {
        var c = new AppConfig { CurrentMode = "Performance" };
        c.Find("Performance")!.FanMode = fan;
        c.Sustained = new() { Mode = SustainedMode.Experimental, ExperimentalApproved = live, DryRun = !live };
        return c;
    }
    static readonly SustainedSupport Ok = new(new HpN1xSustainedProvider(), new(CompatibilityLevel.Validated, "test"));
    static readonly DateTime Now = Fake.T0;
    static ReassertRequest Req(double ageSec = 2) => new("id", Now.AddSeconds(-ageSec), "test", Ok.Provider!.Id);

    [Fact] public void AllowedWhenEveryGuardPasses() => Assert.Null(ReassertGate.Check(Cfg(), true, Ok, Now.AddMinutes(-5), Now, Req(), 35, 72));
    [Fact] public void RefusesStaleRequests() => Assert.Contains("expired", ReassertGate.Check(Cfg(), true, Ok, null, Now, Req(120), 35, 72));
    [Fact] public void RefusesWithoutApproval() => Assert.Contains("not enabled", ReassertGate.Check(Cfg(live: false), true, Ok, null, Now, Req(), 35, 72));
    [Fact] public void RefusesOnBattery() => Assert.Contains("AC", ReassertGate.Check(Cfg(), false, Ok, null, Now, Req(), 35, 72));
    [Fact] public void RefusesUnvalidatedHardware() => Assert.NotNull(ReassertGate.Check(Cfg(), true, new(null, new(CompatibilityLevel.Unsupported, "no")), null, Now, Req(), 35, 72));
    [Fact] public void EnforcesItsOwnRateLimit() => Assert.Contains("rate limit", ReassertGate.Check(Cfg(), true, Ok, Now.AddSeconds(-20), Now, Req(), 35, 72));
    [Fact] public void RefusesPowerLimitedFanModes() => Assert.Contains("Cool/Quiet", ReassertGate.Check(Cfg(fan: FirmwareThermal.Quiet), true, Ok, null, Now, Req(), 35, 72));

    [Fact]
    public void RefusesWhileWindowsDefaultsAreActive()
    {
        var c = Cfg(); c.Suspended = true;
        Assert.Contains("Windows defaults", ReassertGate.Check(c, true, Ok, null, Now, Req(), 35, 72));
    }

    [Fact]
    public void ReSendsTheActiveProfilesFanMode()
    {
        Assert.Equal(FirmwareThermal.Performance, HpN1xSustainedProvider.Target(Cfg().Find("Performance")!.ThermalPreset));
        Assert.Equal(FirmwareThermal.Adaptive, HpN1xSustainedProvider.Target(Cfg(fan: null).Find("Performance")!.ThermalPreset));
    }

    [Theory]
    [InlineData("other-oem", "quiet")]
    [InlineData("hp", "unrecognized")]
    public void IncompatiblePresetCannotTriggerAnHpRecovery(string provider, string preset)
    {
        var cfg = Cfg();
        cfg.Find(cfg.CurrentMode)!.ThermalPreset = new(provider, preset);
        Assert.Null(HpN1xSustainedProvider.Target(cfg.Find("Performance")!.ThermalPreset));
        Assert.Contains("no compatible HP thermal preset", ReassertGate.Check(cfg, true, Ok, null, Now, Req(), 35, 72));
    }
}

public class BatteryTests
{
    [Fact]
    public void HpBatteryQueryTemperatureIsBytesTenAndEleven()
    {
        // Real answer of HP WMI 0x07 on the test unit (first 12 bytes): 08 14 47 13 47 13 01 00 02 00 21 00 → 33 °C.
        var data = new byte[128];
        new byte[] { 0x08, 0x14, 0x47, 0x13, 0x47, 0x13, 0x01, 0x00, 0x02, 0x00, 0x21, 0x00 }.CopyTo(data, 0);
        Assert.Equal(33, SparkHelper.Core.Platform.HpBattery.ParseTemperatureC(data));
        Assert.Null(SparkHelper.Core.Platform.HpBattery.ParseTemperatureC(new byte[128]));   // 0 °C: no reading
        Assert.Null(SparkHelper.Core.Platform.HpBattery.ParseTemperatureC(new byte[4]));
    }

    static AppConfig Live()
    {
        var c = new AppConfig { CurrentMode = "Performance" };
        c.Sustained = new() { Mode = SustainedMode.Experimental, ExperimentalApproved = true, DryRun = false };
        return c;
    }
    static readonly SustainedSupport Ok = new(new HpN1xSustainedProvider(), new(CompatibilityLevel.Validated, "test"));

    [Fact]
    public void GateRefusesHotOrUnknownBattery()
    {
        var req = new ReassertRequest("id", Fake.T0, "t", Ok.Provider!.Id);
        Assert.Null(ReassertGate.Check(Live(), true, Ok, null, Fake.T0, req, 38, 72));
        Assert.Contains("battery 46", ReassertGate.Check(Live(), true, Ok, null, Fake.T0, req, 46, 72));
        Assert.Contains("unavailable", ReassertGate.Check(Live(), true, Ok, null, Fake.T0, req, null, 72));
    }

    [Fact]
    public void BatteryLimitIsClamped()
    {
        Assert.Equal(50, new SustainedSettings { BatteryMaxC = 70 }.Normalized().BatteryMaxC);
        Assert.Equal(40, new SustainedSettings { BatteryMaxC = 20 }.Normalized().BatteryMaxC);
    }

    [Fact]
    public void ControllerHoldsWhileBatteryIsHotWithHysteresis()
    {
        var w = new FakeReasserter();
        var s = new SustainedSettings { Mode = SustainedMode.Experimental, ExperimentalApproved = true, DryRun = false };
        var c = new SustainedController(w, () => s, () => Ok);
        for (double t = 0; t < 60; t += 2) c.Observe(Fake.S(t, 27.7, 0x400, soc: 62) with { BatteryTempC = 46 });
        Assert.Equal(0, w.Starts);
        Assert.Equal(ControllerState.ThermalHold, c.State);
        for (double t = 60; t < 120; t += 2) c.Observe(Fake.S(t, 27.7, 0x400, soc: 62) with { BatteryTempC = 43 });   // below 45, not below 42
        Assert.Equal(0, w.Starts);
        for (double t = 120; t < 160; t += 2) c.Observe(Fake.S(t, 27.7, 0x400, soc: 62) with { BatteryTempC = 41 });
        Assert.Equal(1, w.Starts);
    }

    [Fact]
    public void HelperGuardRefusalIsNotAFailure()
    {
        var w = new FakeReasserter { Ok = false, FailMessage = "refused: battery 46 °C ≥ 45 °C" };
        var s = new SustainedSettings { Mode = SustainedMode.Experimental, ExperimentalApproved = true, DryRun = false };
        var c = new SustainedController(w, () => s, () => Ok);
        for (double t = 0; t < 400; t += 2) c.Observe(Fake.S(t, 27.7, 0x400, soc: 62));
        Assert.True(w.Starts >= 3);
        Assert.Equal(0, c.TotalFailures);
        Assert.NotEqual(ControllerState.Fault, c.State);
        Assert.Contains(c.Events, e => e.Kind == "refused");
    }
}

public class BenchSummaryTests
{
    [Fact]
    public void CheckpointsAverageRealSamplesAndSkipPointsPastTheEnd()
    {
        var s = Enumerable.Range(0, 6 * 30 + 1).Select(i => Fake.S(i * 2, i * 2 < 180 ? 55 : 28, i * 2 < 180 ? 0x4UL : 0x400UL)).ToList();   // 6 min
        var cps = BenchSummary.ComputeCheckpoints(s, Fake.T0);
        Assert.Equal(new[] { "start", "2 min", "5 min", "end (6.0 min)" }, cps.Select(c => c.At));
        Assert.Equal(55, cps[0].GpuW);
        Assert.Equal(28, cps[2].GpuW);
        Assert.Equal(1.0, cps[2].Reliability);
        Assert.Null(cps[0].Tflops);
    }
}

public class RecorderTests
{
    [Fact]
    public void WorkloadLog_IgnoresLinesThatArriveAfterItIsClosed()
    {
        string dir = Directory.CreateTempSubdirectory("sh-workload-").FullName;
        try
        {
            string path = Path.Combine(dir, "workload.log");
            var log = new SustainedBenchRunner.WorkloadLog(path);
            log.Write("first");
            log.Write(null);   // end of stream
            log.Dispose();
            log.Write("late line");   // an output handler still draining: dropped, no ObjectDisposedException
            log.Dispose();
            Assert.Equal(["first"], File.ReadAllLines(path));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void OlderHeaderStartsANewFile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sh-rec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "telemetry-day.csv"), "time,ac,gpu_w\n2026-11-23T00:00:00,1,5\n");
            using (var r = new SustainedRecorder(dir, "day"))
            {
                Assert.EndsWith("telemetry-day-2.csv", r.CsvPath);
                r.Write(Fake.S(0, 50) with { BatteryTempC = 38, GpuCoreMv = 805, ProviderId = "test-oem", BatteryChargeW = 35.4 });
            }
            var lines = File.ReadAllLines(Path.Combine(dir, "telemetry-day-2.csv"));
            Assert.Equal(SustainedRecorder.CsvHeader, lines[0]);
            Assert.EndsWith(",38,805,test-oem,35.4,,", lines[1]);
            using (var again = new SustainedRecorder(dir, "day")) Assert.EndsWith("telemetry-day-2.csv", again.CsvPath);   // same header: append
        }
        finally { Directory.Delete(dir, true); }
    }
}
