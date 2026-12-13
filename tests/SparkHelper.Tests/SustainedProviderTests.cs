using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sustained;
using Xunit;

namespace SparkHelper.Tests;

public class SustainedProviderTests
{
    // Deliberately uses a different sensor, preset, trigger and recovery measure than the HP adapter.
    sealed class FixtureProvider(string id = "fixture-series") : ISustainedProvider
    {
        public string Id => id;
        public string ApprovalText => "Reassert the render preset on the fixture.";
        public ThermalPresetSelection PerformancePreset { get; } = new("fixture", "render");
        public CompatibilityLevel Level = CompatibilityLevel.Validated;
        public bool ProbeFails, WriteFails;
        public List<ThermalPresetSelection?> Writes { get; } = [];
        public Compatibility Probe(PlatformIdentity machine) => ProbeFails ? throw new IOException("probe failed") : new(Level, "fixture");
        public bool Recognizes(ThermalPresetSelection? preset) => preset is null || preset == PerformancePreset;
        public string? Refusal(ThermalPresetSelection? preset) => Recognizes(preset) ? null : "foreign preset";
        public (double?, string?) SocTemperature(IReadOnlyDictionary<string, double> zones) =>
            zones.TryGetValue("junction", out var c) ? (c, "junction") : (null, null);
        public double? ReadBatteryC() => 33;
        public ProfileApplyStep Reassert(ThermalPresetSelection? preset)
        {
            Writes.Add(preset);
            if (WriteFails) throw new IOException("fixture write failed");
            return new("fanMode", ProfileStepStatus.Applied, "fixture recovery");
        }
        public Classification Classify(IReadOnlyList<SustainedSample> samples, uint? cap, ThermalPresetSelection? preset) =>
            new(Bottleneck.Unconstrained, "fixture telemetry");
        public string? DetectDecline(IReadOnlyList<SustainedSample> samples, Classification classification, DateTime? lastWrite, double? reference) =>
            samples[^1].GpuMhz == 777 ? "fixture clock signature" : null;
        public RecoveryVerdict Verify(IReadOnlyList<SustainedSample> before, IReadOnlyList<SustainedSample> after, double? reference) =>
            new(after[^1].GpuMhz == 999, "fixture clock readback");
    }

    readonly FixtureProvider _provider = new();
    SustainedSupport Support => new SustainedProviderRegistry(_provider).Resolve(Fake.Omnibook());

    AppConfig Approved()
    {
        var cfg = new AppConfig { CurrentMode = "Performance" };
        cfg.Find(cfg.CurrentMode)!.ThermalPreset = _provider.PerformancePreset;
        cfg.Sustained = new() { Mode = SustainedMode.Experimental, ExperimentalApproved = true, ApprovedProviderId = _provider.Id, DryRun = false };
        return cfg;
    }

    (ReassertResult Result, bool Attempted) Execute(AppConfig cfg, string providerId, double? battery = 33, double? soc = 77) =>
        ReassertGate.Execute(cfg, true, Support, null, Fake.T0, new("request", Fake.T0, "fixture", providerId), battery, soc);

    [Theory]
    [InlineData(2515, 20)]
    [InlineData(2561, 26)]
    public void HpIgnoresHighClockReliabilityFlagFromRecordedFaults(int mhz, int watts)
    {
        var support = SustainedProviderRegistry.BuiltIn.Resolve(Fake.Omnibook());
        var writer = new FakeReasserter();
        var live = new SustainedSettings { Mode = SustainedMode.Experimental, ExperimentalApproved = true, DryRun = false };
        var controller = new SustainedController(writer, () => live, () => support);
        for (int sec = 0; sec < 240; sec += 2)
            controller.Observe(Fake.S(sec, watts, 0x400, mhz: (uint)mhz, pstate: 0));
        Assert.Equal(Bottleneck.UnconfirmedPlatformLimit, controller.LastClassification!.Kind);
        Assert.Equal(0, writer.Starts);
        Assert.Equal(0, controller.TotalFailures);
    }

    [Fact]
    public void HpRequiresCurrentEvidenceAndStillRecoversAtReducedClocks()
    {
        var hp = new HpN1xSustainedProvider();
        var samples = Enumerable.Range(0, 60).Select(i => Fake.S(i * 2, 38, 0x400, mhz: 2100)).ToList();
        var confirmed = hp.Classify(samples, null, null);
        Assert.NotNull(hp.DetectDecline(samples, confirmed, null, null));
        samples.Add(Fake.S(120, 51, 0x1, mhz: 2340));
        var cleared = hp.Classify(samples, null, null);
        Assert.Equal(Bottleneck.UnconfirmedPlatformLimit, cleared.Kind);
        Assert.Null(hp.DetectDecline(samples, cleared, null, null));
        samples.Add(Fake.S(122, 38, 0x400) with { GpuMhz = null });
        var missingClock = hp.Classify(samples, null, null);
        Assert.Null(hp.DetectDecline(samples, missingClock, null, null));
    }

    [Theory]
    [InlineData(new[] { 1573, 1430, 1592, 1586, 1573, 1456, 1469 })]
    [InlineData(new[] { 1631, 1410, 1579, 1436, 1631, 1631, 1456 })]
    public void HpDoesNotReassertWhileAProfileCapHoldsTheUpperEndOfBusyClocks(int[] capped)
    {
        var support = SustainedProviderRegistry.BuiltIn.Resolve(Fake.Omnibook());
        var writer = new FakeReasserter();
        var live = new SustainedSettings { Mode = SustainedMode.Experimental, ExperimentalApproved = true, DryRun = false };
        var controller = new SustainedController(writer, () => live, () => support, capMhz: () => 1650);
        for (int i = 0; i < 90; i++)
            controller.Observe(Fake.S(i * 2, 21, 0x400, mhz: (uint)capped[i % capped.Length]));
        Assert.Equal(Bottleneck.ConfiguredCap, controller.LastClassification!.Kind);
        Assert.Equal(0, writer.Starts);

        // The same cap must still allow a recovery when recent busy clocks fall well below it.
        for (int i = 90; i < 130; i++)
            controller.Observe(Fake.S(i * 2, 21, 0x400, mhz: 1040));
        Assert.Equal(1, writer.Starts);
    }

    [Fact]
    public void HpRecognizesTheRecordedFiftyToFiftySevenWattRecovery()
    {
        var hp = new HpN1xSustainedProvider();
        var before = Enumerable.Range(0, 6).Select(i => Fake.S(2 * i, 50)).ToArray();
        var after = Enumerable.Range(0, 11).Select(i => Fake.S(12 + 2 * i, 57)).ToArray();
        Assert.True(hp.Verify(before, after, 58).Recovered);
    }

    [Fact]
    public void RegistryRequiresOneRecognizedAndValidatedProvider()
    {
        var second = new FixtureProvider("second");
        var registry = new SustainedProviderRegistry(_provider, second);
        second.Level = CompatibilityLevel.UnverifiedFirmware;
        Assert.Null(registry.Resolve(Fake.Omnibook()).Provider);
        second.Level = CompatibilityLevel.Unsupported;
        Assert.Same(_provider, registry.Resolve(Fake.Omnibook()).Provider);
        second.ProbeFails = true;
        Assert.False(registry.Resolve(Fake.Omnibook()).Available);
        _provider.Level = CompatibilityLevel.UnverifiedFirmware;
        Assert.False(Support.Available);
        Assert.Throws<ArgumentException>(() => new SustainedProviderRegistry(_provider, new FixtureProvider(_provider.Id)));
    }

    [Fact]
    public void SelectingOemModeUsesProviderPresetAndPreservesForeignProfile()
    {
        var cfg = Approved();
        var profile = cfg.Find(cfg.CurrentMode)!;
        profile.ThermalPreset = null;
        Assert.Equal((true, (string?)null), SustainedManager.SelectMode(cfg, SustainedMode.OemPerformance, Support));
        Assert.Equal(_provider.PerformancePreset, profile.ThermalPreset);
        profile.ThermalPreset = new("other", "render");
        Assert.NotNull(SustainedManager.SelectMode(cfg, SustainedMode.Experimental, Support).Refusal);
        Assert.Equal(SustainedMode.OemPerformance, cfg.Sustained.Mode);
        Assert.Equal("other", profile.ThermalPreset.ProviderId);
    }

    [Fact]
    public void PrivilegedDispatchChecksProviderApprovalRequestAndPreset()
    {
        var cfg = Approved();
        Assert.True(Execute(cfg, _provider.Id).Result.Ok);
        cfg.Sustained.ApprovedProviderId = null; // Legacy HP approval
        Assert.False(Execute(cfg, _provider.Id).Attempted);
        Assert.True(cfg.Sustained.ApprovedFor(HpN1xSustainedProvider.ProviderId));
        cfg.Sustained.ApprovedProviderId = _provider.Id;
        Assert.False(Execute(cfg, "other").Attempted);
        cfg.Find(cfg.CurrentMode)!.ThermalPreset = new("other", "render");
        Assert.False(Execute(cfg, _provider.Id).Attempted);
        Assert.Equal(_provider.PerformancePreset, Assert.Single(_provider.Writes));
    }

    [Theory]
    [InlineData(null, 72d)]
    [InlineData(33d, null)]
    [InlineData(46d, 72d)]
    [InlineData(33d, 93d)]
    [InlineData(33d, double.NaN)]
    public void HelperRequiresSafeFreshTemperatures(double? battery, double? soc)
    {
        Assert.False(Execute(Approved(), _provider.Id, battery, soc).Attempted);
        Assert.Empty(_provider.Writes);
    }

    [Fact]
    public void BackendErrorCountsAsAttemptForRateLimiting()
    {
        _provider.WriteFails = true;
        var (result, attempted) = Execute(Approved(), _provider.Id);
        Assert.True(attempted);
        Assert.False(result.Ok);
        Assert.Contains("fixture write failed", result.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ControllerUsesOemTriggerAndVerificationWithScopedConsent(bool approved)
    {
        var cfg = Approved();
        if (!approved) cfg.Sustained.ApprovedProviderId = "other";
        var support = Support;
        var writer = new FakeReasserter();
        var controller = new SustainedController(writer, () => cfg.Sustained, () => support, preset: () => _provider.PerformancePreset);
        for (int sec = 0; sec < 60; sec += 2)
            controller.Observe(Fake.S(sec, 40, reasons: 0, mhz: sec <= 12 ? 777u : 999u));
        Assert.Equal(approved ? 1 : 0, controller.Successes);
        Assert.Equal(approved ? 0 : 1, controller.DryRunDecisions);
        Assert.Equal(approved ? _provider.Id : null, writer.LastProviderId);
        Assert.Equal("fixture telemetry", controller.LastClassification!.Explanation);
    }
}
