using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;
using Xunit;

namespace SparkHelper.Tests;

public class ThermalPresetTests
{
    [Fact]
    public void ProviderIdsAreUniqueEvenWhenOnlyOneProviderIsPresent() =>
        Assert.Throws<ArgumentException>(() => new ThermalPresetRegistry(new TestThermalPresets(), new TestThermalPresets { IsPresent = false }));

    [Theory]
    [InlineData("adaptive", FirmwareThermal.Adaptive, false)]
    [InlineData("performance", FirmwareThermal.Performance, false)]
    [InlineData("balanced", FirmwareThermal.Balanced, false)]
    [InlineData("cool", FirmwareThermal.Cool, true)]
    [InlineData("quiet", FirmwareThermal.Quiet, true)]
    public void HpLegacyPresetKeepsItsLabelWarningAndFirmwareValue(string id, FirmwareThermal mode, bool limitsPower)
    {
        var hp = new TestHpBackend { Current = mode };
        var registry = new ThermalPresetRegistry(hp.Provider, new TestThermalPresets { IsPresent = false });
        var selection = new ThermalPresetSelection("hp", id);

        Assert.Equal(selection, HpThermalPresets.FromLegacy(mode));
        Assert.Equal(mode, HpThermalPresets.ToLegacy(selection));
        var resolved = registry.Resolve(selection);
        Assert.Equal(selection, resolved.Selection);
        var preset = Assert.IsType<ThermalPreset>(resolved.Preset);
        Assert.Equal(HpThermalProfile.Label(mode), preset.Label);
        Assert.Equal(limitsPower ? HpThermalProfile.PowerLimitWarning : null, preset.Warning);
        Assert.Equal(preset, registry.ReadCurrent());
        Assert.Equal(ProfileStepStatus.Applied, registry.Apply(selection).Status);
        Assert.Equal(mode, Assert.Single(hp.Writes));
    }

    [Theory]
    [InlineData("perf", "performance")]
    [InlineData("HP:PeRf", "performance")]
    [InlineData(" default ", "adaptive")]
    [InlineData(" auto ", "adaptive")]
    [InlineData("smart", "adaptive")]
    [InlineData(" Cool ", "cool")]
    public void HpCommandAliasesProduceStableIds(string command, string id)
    {
        var registry = new ThermalPresetRegistry(new TestHpBackend().Provider);

        Assert.Equal(new ThermalPresetSelection("hp", id), registry.Parse(command));
        Assert.Throws<ArgumentException>(() => registry.Parse("other:performance"));
        Assert.Throws<ArgumentException>(() => registry.Parse("turbo"));
    }

    [Fact]
    public void HpDefaultAndUnavailableReadbackRetainTheirBehavior()
    {
        var hp = new TestHpBackend();
        var registry = new ThermalPresetRegistry(hp.Provider);

        Assert.Null(registry.ReadCurrent());
        hp.Current = (FirmwareThermal)99;
        Assert.Null(registry.ReadCurrent());
        hp.ReadFails = true;
        Assert.Null(registry.ReadCurrent());
        Assert.Equal(new ThermalPresetSelection("hp", "adaptive"), registry.Resolve(null).Selection);
        Assert.Equal(ProfileStepStatus.Applied, registry.Apply(null).Status);
        Assert.Equal(FirmwareThermal.Adaptive, Assert.Single(hp.Writes));
    }

    [Fact]
    public void NoLocalProviderLeavesFirmwareAlone()
    {
        var hp = new TestHpBackend { IsPresent = false };
        var other = new TestThermalPresets { IsPresent = false };
        var registry = new ThermalPresetRegistry(hp.Provider, other);

        Assert.Equal(ThermalPresetResolutionStatus.Unavailable, registry.Resolve(null).Status);
        Assert.Equal(ProfileStepStatus.Skipped, registry.Apply(null).Status);
        var skipped = registry.Apply(new("hp", "performance"));
        Assert.Equal(ProfileStepStatus.Skipped, skipped.Status);
        Assert.Contains("provider unavailable", skipped.Message);
        Assert.Throws<InvalidOperationException>(() => registry.Parse("performance"));
        Assert.Null(registry.ReadCurrent());
        Assert.Empty(hp.Writes);
        Assert.Empty(other.Writes);
        Assert.Equal(0, hp.Reads);
        Assert.Equal(0, other.Reads);
    }

    [Fact]
    public void AForeignProviderIdNeverDispatchesEvenWhenThePresetIdExistsLocally()
    {
        var other = new TestThermalPresets();
        var registry = new ThermalPresetRegistry(new TestHpBackend { IsPresent = false }.Provider, other);
        var selection = new ThermalPresetSelection("hp", "performance");

        var result = registry.Resolve(selection);
        Assert.Equal(ThermalPresetResolutionStatus.ProviderMismatch, result.Status);
        Assert.Null(result.Selection);
        Assert.Equal(other.Description.Id, result.Provider?.Id);
        var skipped = registry.Apply(selection);
        Assert.Equal(ProfileStepStatus.Skipped, skipped.Status);
        Assert.Contains("'hp'", skipped.Message);
        Assert.Contains("'fixture'", skipped.Message);
        Assert.Empty(other.Writes);
    }

    [Fact]
    public void UnknownOrMalformedPresetDoesNotFallBackToTheLocalDefault()
    {
        var hp = new TestHpBackend();
        var registry = new ThermalPresetRegistry(hp.Provider);
        ThermalPresetSelection[] selections = [new("hp", "turbo"), new("hp", null!), HpThermalPresets.FromLegacy((FirmwareThermal)99)!];

        foreach (var selection in selections)
        {
            Assert.Equal(ThermalPresetResolutionStatus.UnknownPreset, registry.Resolve(selection).Status);
            Assert.Equal(ProfileStepStatus.Skipped, registry.Apply(selection).Status);
            Assert.Null(HpThermalPresets.ToLegacy(selection));
        }
        Assert.Empty(hp.Writes);
    }

    [Fact]
    public void MultipleLocalProvidersSuppressDefaultAndExplicitOperations()
    {
        var hp = new TestHpBackend();
        var other = new TestThermalPresets();
        var registry = new ThermalPresetRegistry(hp.Provider, other);
        var selection = new ThermalPresetSelection("hp", "performance");

        Assert.Equal(ThermalPresetResolutionStatus.Ambiguous, registry.Resolve(null).Status);
        Assert.Equal(ThermalPresetResolutionStatus.Ambiguous, registry.Resolve(selection).Status);
        Assert.Equal(ProfileStepStatus.Skipped, registry.Apply(null).Status);
        Assert.Equal(ProfileStepStatus.Skipped, registry.Apply(selection).Status);
        Assert.Throws<InvalidOperationException>(() => registry.Parse("hp:performance"));
        Assert.Null(registry.ReadCurrent());
        Assert.Empty(hp.Writes);
        Assert.Empty(other.Writes);
        Assert.Equal(0, hp.Reads);
        Assert.Equal(0, other.Reads);
    }

    [Fact]
    public void ASeparateWritingProcessResolvesThePersistedSelectionLocally()
    {
        var hp = new TestHpBackend();
        var desktop = new ThermalPresetRegistry(hp.Provider, new TestThermalPresets { IsPresent = false });
        var other = new TestThermalPresets();
        var writer = new ThermalPresetRegistry(new TestHpBackend { IsPresent = false }.Provider, other);
        var selection = desktop.Parse("perf");

        Assert.Equal(ProfileStepStatus.Skipped, writer.Apply(selection).Status);
        Assert.Empty(hp.Writes);
        Assert.Empty(other.Writes);

        Assert.Equal(new ThermalPresetSelection("fixture", "firmware-managed"), writer.Resolve(null).Selection);
        Assert.Equal(ProfileStepStatus.Applied, writer.Apply(null).Status);
        Assert.Equal("firmware-managed", Assert.Single(other.Writes));
        Assert.Equal("firmware-managed", writer.ReadCurrent()?.Id);
        Assert.Equal(new ThermalPresetSelection("fixture", "performance"), writer.Parse("render"));
    }

    [Fact]
    public void ApplyRechecksProviderAvailabilityAfterAnEarlierResolution()
    {
        var hp = new TestHpBackend();
        var other = new TestThermalPresets { IsPresent = false };
        var registry = new ThermalPresetRegistry(hp.Provider, other);
        var selection = new ThermalPresetSelection("hp", "balanced");
        Assert.Equal(selection, registry.Resolve(selection).Selection);

        other.IsPresent = true;
        Assert.Equal(ProfileStepStatus.Skipped, registry.Apply(selection).Status);
        Assert.Empty(hp.Writes);
        Assert.Empty(other.Writes);
    }

    [Fact]
    public void RegisteredSelectionsCanBeValidatedWithoutProbingHardware()
    {
        var hp = new HpThermalPresets(() => throw new InvalidOperationException("Unexpected hardware probe"),
            () => throw new InvalidOperationException("Unexpected hardware read"),
            _ => throw new InvalidOperationException("Unexpected hardware write"));
        var registry = new ThermalPresetRegistry(hp);

        Assert.Equal(new ThermalPresetSelection("hp", "quiet"), registry.TryNormalizeRegistered(new("HP", "QUIET")));
        Assert.Null(registry.TryNormalizeRegistered(new("hp", "perf")));
        Assert.Null(registry.TryNormalizeRegistered(new("other", "quiet")));
        Assert.Null(registry.TryNormalizeRegistered(new("hp", "unknown")));
    }

    [Fact]
    public void ProbeFailurePreventsAnotherProviderFromReceivingFirmwareOperations()
    {
        var other = new TestThermalPresets();
        var hp = new TestHpBackend { ProbeFails = true };
        var registry = new ThermalPresetRegistry(other, hp.Provider);
        var selection = new ThermalPresetSelection("fixture", "performance");

        Assert.Equal(ThermalPresetResolutionStatus.DetectionFailed, registry.Resolve(selection).Status);
        var failed = registry.Apply(selection);
        Assert.Equal(ProfileStepStatus.Failed, failed.Status);
        Assert.Contains("fixture probe failed", failed.Message);
        Assert.Null(registry.ReadCurrent());
        Assert.Empty(other.Writes);
        Assert.Empty(hp.Writes);
        Assert.Equal(0, other.Reads);
    }

    [Fact]
    public void ApplyReportsFirmwareFailureWithNoAttemptToFallBack()
    {
        var other = new TestThermalPresets { CurrentPresetId = "firmware-managed", WriteStatus = ProfileStepStatus.Failed };
        var registry = new ThermalPresetRegistry(other);

        var failed = registry.Apply(new("fixture", "performance"));

        Assert.Equal(ProfileStepStatus.Failed, failed.Status);
        Assert.Contains("Fixture preset performance failed", failed.Message);
        Assert.Equal("performance", Assert.Single(other.Writes));
        Assert.Equal("firmware-managed", registry.ReadCurrent()?.Id);
    }

    [Fact]
    public void ApplyContainsExceptionsFromFirmwareWrites()
    {
        var hp = new TestHpBackend { WriteThrows = true };
        var registry = new ThermalPresetRegistry(hp.Provider);

        var failed = registry.Apply(new("hp", "performance"));

        Assert.Equal(ProfileStepStatus.Failed, failed.Status);
        Assert.Contains("Performance", failed.Message);
        Assert.Contains("fixture write failed", failed.Message);
        Assert.Equal(FirmwareThermal.Performance, Assert.Single(hp.Writes));
    }

    sealed class TestHpBackend
    {
        public TestHpBackend() => Provider = new(Probe, Read, Apply);

        public HpThermalPresets Provider { get; }
        public bool IsPresent { get; set; } = true;
        public bool ProbeFails { get; set; }
        public FirmwareThermal? Current { get; set; }
        public bool ReadFails { get; set; }
        public bool WriteThrows { get; set; }
        public int Reads { get; private set; }
        public List<FirmwareThermal> Writes { get; } = [];

        bool Probe() => ProbeFails ? throw new InvalidOperationException("fixture probe failed") : IsPresent;

        FirmwareThermal? Read()
        {
            Reads++;
            if (ReadFails) throw new UnauthorizedAccessException();
            return Current;
        }

        ProfileApplyStep Apply(FirmwareThermal mode)
        {
            Writes.Add(mode);
            if (WriteThrows) throw new InvalidOperationException("fixture write failed");
            Current = mode;
            return new("fanMode", ProfileStepStatus.Applied, $"Fan mode -> {mode}: OK");
        }
    }
}

// A second provider used entirely in memory. The shared performance ID catches accidental cross-provider dispatch.
internal sealed class TestThermalPresets : IThermalPresets
{
    public ThermalPresetProvider Description { get; } = new("fixture", "Fixture firmware",
        Array.AsReadOnly<ThermalPreset>([new("firmware-managed", "Let firmware manage cooling"), new("performance", "Render cooling")]),
        "firmware-managed");

    public bool IsPresent { get; set; } = true;
    /// <summary>Set to a sentence to make the fixture behave like a provider on a laptop it was not validated on.</summary>
    public string? UnvalidatedReason { get; set; }
    public string? Unvalidated(SparkHelper.Core.Sustained.PlatformIdentity identity) => UnvalidatedReason;
    public string? CurrentPresetId { get; set; }
    public ProfileStepStatus WriteStatus { get; set; } = ProfileStepStatus.Applied;
    public List<string> Writes { get; } = [];
    public int Reads { get; private set; }

    public string? ParseAlias(string word) => string.Equals(word, "render", StringComparison.OrdinalIgnoreCase) ? "performance" : null;

    public string? ReadCurrentId()
    {
        Reads++;
        return CurrentPresetId;
    }

    public ProfileApplyStep Apply(string presetId)
    {
        Writes.Add(presetId);
        if (WriteStatus == ProfileStepStatus.Applied) CurrentPresetId = presetId;
        string result = WriteStatus == ProfileStepStatus.Applied ? "applied" : "failed";
        return new("fanMode", WriteStatus, $"Fixture preset {presetId} {result}");
    }
}
