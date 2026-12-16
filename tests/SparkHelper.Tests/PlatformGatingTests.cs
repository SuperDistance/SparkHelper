using SparkHelper.Core.Config;
using SparkHelper.Core.Memory;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sustained;
using SparkHelper.Tests.Examples;
using Xunit;

namespace SparkHelper.Tests;

/// <summary>Anything tied to one vendor, model or firmware stays off, or opt-in, everywhere else.</summary>
public class PlatformGatingTests
{
    sealed class HpFirmware
    {
        public FirmwareThermal? Current = FirmwareThermal.Adaptive;
        public int Reads, Writes;
        public HpThermalPresets Provider(bool present = true) => new(() => present, () => { Reads++; return Current; },
            mode => { Writes++; Current = mode; return new("fanMode", ProfileStepStatus.Applied, $"Fan mode -> {mode}: OK"); },
            HpThermalPresets.NotValidatedOn);
    }

    static readonly ThermalPresetSelection HpPerformance = new(HpThermalPresets.ProviderId, "performance");

    [Fact]
    public void HpPresetsAreValidatedOnlyOnTheOmniBook()
    {
        Assert.Null(HpThermalPresets.NotValidatedOn(Fake.Omnibook()));
        Assert.Contains("EliteBook", HpThermalPresets.NotValidatedOn(Fake.OtherHp()));
        Assert.NotNull(HpThermalPresets.NotValidatedOn(Fake.Omnibook(board: "8F23")));
        Assert.NotNull(HpThermalPresets.NotValidatedOn(Fake.Omnibook(arch: "X64")));
    }

    [Fact]
    public void OnTheValidatedLaptopHpPresetsWorkWithoutAnyOptIn()
    {
        var hp = new HpFirmware();
        var registry = new ThermalPresetRegistry(() => Fake.Omnibook(), _ => false, hp.Provider());
        Assert.Null(registry.Experimental());
        Assert.Equal(ProfileStepStatus.Applied, registry.Apply(HpPerformance).Status);
        Assert.Equal(1, hp.Writes);
    }

    [Fact]
    public void OnAnotherHpLaptopNothingIsReadOrWrittenUntilTheUserOptsIn()
    {
        var hp = new HpFirmware();
        var registry = new ThermalPresetRegistry(Fake.OtherHp, _ => false, hp.Provider());

        var state = registry.Experimental();
        Assert.NotNull(state);
        Assert.False(state.Enabled);
        Assert.Equal(ThermalPresetResolutionStatus.ExperimentalNotEnabled, registry.Resolve(HpPerformance).Status);
        Assert.Equal(ProfileStepStatus.Skipped, registry.Apply(HpPerformance).Status);
        Assert.Null(registry.ReadCurrent());
        Assert.Throws<InvalidOperationException>(() => registry.Parse("performance"));
        Assert.Equal(0, hp.Reads + hp.Writes);

        // Exit, Restore and uninstall ask for the firmware default (null): that must not reach the firmware either.
        Assert.Null(ModeManager.ApplyThermalPreset(registry, selection: null, elevated: true, helperQueued: null, () => true));
        // A profile that names a preset reports the skipped step with the reason.
        var step = ModeManager.ApplyThermalPreset(registry, HpPerformance, elevated: true, helperQueued: null, () => true);
        Assert.Equal(ProfileStepStatus.Skipped, step!.Status);
        Assert.Contains("experimental", step.Message);
        Assert.Equal(0, hp.Reads + hp.Writes);
    }

    [Fact]
    public void TheOptInBelongsToOneProviderOnOneModel()
    {
        var hp = new HpFirmware();
        string key = ThermalPresetRegistry.ApprovalKey(HpThermalPresets.ProviderId, Fake.OtherHp());
        var enabled = new ThermalPresetRegistry(Fake.OtherHp, k => k == key, hp.Provider());
        Assert.True(enabled.Experimental()!.Enabled);
        Assert.Equal(ProfileStepStatus.Applied, enabled.Apply(HpPerformance).Status);
        Assert.Equal(1, hp.Writes);

        // The same stored key on a different model (a copied config.json) enables nothing.
        var moved = new ThermalPresetRegistry(() => Fake.OtherHp() with { Model = "HP ZBook 8 G1", Board = "8E11" }, k => k == key, hp.Provider());
        Assert.False(moved.Experimental()!.Enabled);
        Assert.Equal(ProfileStepStatus.Skipped, moved.Apply(HpPerformance).Status);
        Assert.Equal(1, hp.Writes);
    }

    [Fact]
    public void WithoutTheInterfaceThereIsNothingToEnable()
    {
        var registry = new ThermalPresetRegistry(Fake.OtherMaker, _ => true, new HpFirmware().Provider(present: false));
        Assert.Null(registry.Experimental());
        Assert.Equal(ThermalPresetResolutionStatus.Unavailable, registry.Resolve(null).Status);
    }

    [Fact]
    public void TunedProfilesAreUsedOnlyOnTheLaptopTheyWereMeasuredOn()
    {
        var tuned = ModeProfile.DefaultsFor(Fake.Omnibook());
        Assert.Contains(tuned, m => m.CpuFreqMaxAc is > 0);
        Assert.Contains(tuned, m => m.GpuMaxClockMHz is > 0);
        Assert.Contains(tuned, m => m.ThermalPreset is not null);

        foreach (var other in new[] { Fake.OtherHp(), Fake.OtherMaker(), PlatformIdentity.Unknown })
        {
            var generic = ModeProfile.DefaultsFor(other);
            Assert.Equal(tuned.Select(m => m.Name), generic.Select(m => m.Name));
            // Only settings every Windows laptop has: no clock caps and no firmware preset.
            Assert.All(generic, m => Assert.True(m.CpuFreqMaxAc is 0 && m.CpuFreqMaxDc is 0));
            Assert.All(generic, m => Assert.Null(m.GpuMaxClockMHz));
            Assert.All(generic, m => Assert.Null(m.ThermalPreset));
            Assert.All(generic, m => Assert.False(string.IsNullOrWhiteSpace(m.Description)));
        }
    }

    [Fact]
    public void FirstRunOnAnotherLaptopStartsGenericWithAutoSwitchOff()
    {
        // Windows could not identify the laptop (WMI failed): treated like any other laptop.
        foreach (var laptop in new[] { Fake.OtherHp(), Fake.OtherMaker(), PlatformIdentity.Unknown })
        {
            var other = new AppConfig();
            Assert.True(AppConfig.Migrate(other, () => new OriginalSettings(), identity: () => laptop, freshConfig: true));
            Assert.False(other.AutoSwitch);
            Assert.All(other.Modes, m => Assert.Null(m.GpuMaxClockMHz));
            Assert.All(other.Modes, m => Assert.Null(m.ThermalPreset));
            Assert.NotNull(other.Find(other.AcProfile));
            Assert.NotNull(other.Find(other.BatteryProfile));
        }

        var omnibook = new AppConfig();
        Assert.True(AppConfig.Migrate(omnibook, () => new OriginalSettings(), identity: () => Fake.Omnibook(), freshConfig: true));
        Assert.True(omnibook.AutoSwitch);
        Assert.Contains(omnibook.Modes, m => m.GpuMaxClockMHz is > 0);
    }

    [Fact]
    public void AnExistingConfigKeepsItsProfilesOnAnyLaptop()
    {
        static List<ModeProfile> Mine() => new() { new() { Name = "Mine", GpuMaxClockMHz = 1234 } };
        Func<PlatformIdentity> mustNotAsk = () => throw new InvalidOperationException("must not be asked");

        // Migrated before: nothing to decide.
        var existing = new AppConfig { ConfigVersion = AppConfig.CurrentConfigVersion, Originals = new OriginalSettings(), Modes = Mine(), AutoSwitch = true };
        AppConfig.Migrate(existing, () => new OriginalSettings(), identity: mustNotAsk);
        Assert.True(existing.AutoSwitch);
        Assert.Equal(1234u, Assert.Single(existing.Modes).GpuMaxClockMHz);

        // A config.json written by hand before the first launch: its profiles are the user's, on any laptop.
        var handWritten = new AppConfig { Modes = Mine() };
        Assert.True(AppConfig.Migrate(handWritten, () => new OriginalSettings(), identity: mustNotAsk, freshConfig: false));
        Assert.Equal("Mine", Assert.Single(handWritten.Modes).Name);
        Assert.True(handWritten.AutoSwitch);

        // An empty profile list is refilled with what suits the laptop, not with caps measured on another one.
        var emptied = new AppConfig { ConfigVersion = AppConfig.CurrentConfigVersion, Originals = new OriginalSettings(), Modes = new() };
        AppConfig.Migrate(emptied, () => new OriginalSettings(), identity: () => Fake.OtherHp());
        Assert.NotEmpty(emptied.Modes);
        Assert.All(emptied.Modes, m => Assert.Null(m.GpuMaxClockMHz));
    }

    [Fact]
    public void TheShippedHpProviderIsValidatedOnlyOnTheOmniBook()
    {
        // The production constructor, not a fixture: dropping its model check would make every HP laptop "validated".
        IThermalPresets shipped = new HpThermalPresets();
        Assert.Null(shipped.Unvalidated(Fake.Omnibook()));
        Assert.Contains("OmniBook X 14-ks", shipped.Unvalidated(Fake.OtherHp()));
        Assert.NotNull(shipped.Unvalidated(Fake.OtherMaker()));
        Assert.NotNull(shipped.Unvalidated(PlatformIdentity.Unknown));
    }

    [Fact]
    public void AnUnidentifiedLaptopCannotBeOptedIn()
    {
        // WMI gave no maker, model or board: the key would be "hp|||" and match every laptop in that state.
        var firmware = new HpFirmware();
        var nameless = Fake.OtherHp() with { Manufacturer = null, Model = " ", Board = null };
        Assert.False(nameless.Identified);
        Assert.True(Fake.OtherHp().Identified);
        var registry = new ThermalPresetRegistry(() => nameless, _ => true, firmware.Provider());
        var state = registry.Experimental();
        Assert.NotNull(state);
        Assert.False(state!.Enabled);
        Assert.Equal("", state.ApprovalKey);
        Assert.Contains("cannot be enabled yet", state.Reason);
        Assert.Equal(ThermalPresetResolutionStatus.ExperimentalNotEnabled, registry.Resolve(null).Status);
        Assert.Null(registry.ReadCurrent());
        Assert.Equal(0, firmware.Reads + firmware.Writes);
    }

    [Theory]
    [InlineData(128, 30.4, 96.0, true)]    // RTX Spark, 96 GB carve-out (this laptop on 2026-12-12)
    [InlineData(128, 63.9, 62.5, true)]    // RTX Spark, default carve-out
    [InlineData(32, 31.7, 8.0, false)]     // discrete GPU: all the RAM is visible, the 8 GB are separate VRAM
    [InlineData(16, 15.8, null, false)]    // no NVIDIA GPU
    public void OnlyACarveOutOfSystemRamIsUnifiedMemory(double installed, double osVisible, double? dedicated, bool unified) =>
        Assert.Equal(unified, new MemoryReport(installed, osVisible, 8, dedicated, null, null, null, null, null, null).Unified);

    [Fact]
    public void OldTelemetryIsPrunedAndNothingElseIsTouched()
    {
        string dir = Path.Combine(Path.GetTempPath(), "sparkhelper-prune-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var now = new DateTime(2026, 12, 12, 12, 0, 0);
            string File_(string name, int ageDays)
            {
                string path = Path.Combine(dir, name);
                File.WriteAllText(path, "x");
                File.SetLastWriteTime(path, now.AddDays(-ageDays));
                return path;
            }
            string oldCsv = File_("telemetry-20261101.csv", 41), oldEvents = File_("events-20261101.jsonl", 41);
            string recent = File_("telemetry-20261205.csv", 7), foreign = File_("notes.txt", 400), export = File_("diagnostics-20261101.json", 41);

            Assert.Equal(0, SustainedRecorder.Prune(dir, 0, now));     // 0 = keep everything
            Assert.Equal(2, SustainedRecorder.Prune(dir, 30, now));
            Assert.False(File.Exists(oldCsv) || File.Exists(oldEvents));
            Assert.True(File.Exists(recent) && File.Exists(foreign) && File.Exists(export));
            Assert.Equal(0, SustainedRecorder.Prune(Path.Combine(dir, "missing"), 30, now));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void RetentionIsClampedAndCanBeTurnedOff()
    {
        Assert.Equal(30, new SustainedSettings().Normalized().KeepLogDays);
        Assert.Equal(0, new SustainedSettings { KeepLogDays = 0 }.Normalized().KeepLogDays);
        Assert.Equal(3, new SustainedSettings { KeepLogDays = 1 }.Normalized().KeepLogDays);
    }
}

/// <summary>The rules every laptop provider has to keep, checked on the built-in ones and on the worked example.</summary>
public class LaptopProviderExampleTests
{
    static PlatformIdentity ExampleBook(string bios = "1.08") => new("Example", "Example Book 16", ExampleThermalPresets.Board, bios,
        "Windows 11 build 28000", "Arm64", "621.24", new HashSet<string> { ExampleThermalPresets.InterfaceId });

    sealed class Firmware
    {
        public byte? Mode = 0;
        public int Reads, Writes;
        public ExampleThermalPresets Thermal() => new(() => true, () => { Reads++; return Mode; }, value => { Writes++; Mode = value; return true; });
    }

    [Fact]
    public void EachBuiltInSustainedProviderUsesAPresetOfABuiltInThermalProvider()
    {
        Assert.NotEmpty(SustainedProviderRegistry.BuiltIn.Providers);
        foreach (var provider in SustainedProviderRegistry.BuiltIn.Providers)
        {
            Assert.NotNull(ThermalPresetRegistry.BuiltIn.TryNormalizeRegistered(provider.PerformancePreset));
            Assert.True(provider.Recognizes(provider.PerformancePreset));
            Assert.Null(provider.Refusal(provider.PerformancePreset));
            Assert.False(string.IsNullOrWhiteSpace(provider.ApprovalText));
            // An unknown laptop is never supported, and probing it never throws.
            Assert.Equal(CompatibilityLevel.Unsupported, provider.Probe(PlatformIdentity.Unknown).Level);
        }
    }

    [Fact]
    public void ASecondProviderSitsBesideHpAndEachLaptopGetsItsOwn()
    {
        var firmware = new Firmware();
        var example = new ExampleSustainedProvider(firmware.Thermal(), () => 30);
        var registry = new SustainedProviderRegistry(new HpN1xSustainedProvider(), example);

        Assert.Equal(HpN1xSustainedProvider.ProviderId, registry.Resolve(Fake.Omnibook()).Provider!.Id);
        var onExample = registry.Resolve(ExampleBook());
        Assert.Same(example, onExample.Provider);
        Assert.True(onExample.Available);
        // The right model with firmware nobody checked: recognized, but no control.
        var unverified = registry.Resolve(ExampleBook(bios: "1.09"));
        Assert.Same(example, unverified.Provider);
        Assert.False(unverified.Available);

        // On a laptop neither knows, the message keeps what each provider said.
        var none = registry.Resolve(Fake.OtherMaker());
        Assert.Null(none.Provider);
        Assert.Contains("[hp-n1x] Not an HP OmniBook X 14-ks", none.Compatibility.Reason);
        Assert.Contains("[example-book16] Not an Example Book 16", none.Compatibility.Reason);
        // With a single provider the reason is its own, unchanged.
        Assert.StartsWith("Not an HP OmniBook X 14-ks", new SustainedProviderRegistry(new HpN1xSustainedProvider()).Resolve(Fake.OtherMaker()).Compatibility.Reason);
    }

    [Fact]
    public void TheExampleThermalProviderIsExperimentalOffItsOwnModel()
    {
        var firmware = new Firmware();
        var selection = new ThermalPresetSelection(ExampleThermalPresets.ProviderId, "performance");
        var hpAbsent = new HpThermalPresets(() => false, () => null, _ => throw new InvalidOperationException("HP must not be called"));

        var own = new ThermalPresetRegistry(() => ExampleBook(), _ => false, hpAbsent, firmware.Thermal());
        Assert.Null(own.Experimental());
        Assert.Equal(ProfileStepStatus.Applied, own.Apply(selection).Status);
        Assert.Equal((byte)1, firmware.Mode);
        Assert.True(own.Apply(selection).Unchanged);          // already active: nothing written
        Assert.Equal(1, firmware.Writes);
        Assert.Equal("silent", own.Parse("quiet").PresetId);  // alias

        var sibling = new ThermalPresetRegistry(() => ExampleBook() with { Model = "Example Book 14", Board = "EX14" }, _ => false, hpAbsent, firmware.Thermal());
        int io = firmware.Reads + firmware.Writes;
        Assert.Equal(ThermalPresetResolutionStatus.ExperimentalNotEnabled, sibling.Resolve(selection).Status);
        Assert.Equal(ProfileStepStatus.Skipped, sibling.Apply(selection).Status);
        Assert.Equal(io, firmware.Reads + firmware.Writes);
    }

    [Fact]
    public void TheExampleSustainedProviderRefusesWhatItShould()
    {
        var firmware = new Firmware();
        var provider = new ExampleSustainedProvider(firmware.Thermal(), () => 30);
        Assert.Null(provider.Refusal(provider.PerformancePreset));
        Assert.NotNull(provider.Refusal(new(ExampleThermalPresets.ProviderId, "silent")));
        Assert.NotNull(provider.Refusal(new(HpThermalPresets.ProviderId, "performance")));
        Assert.Equal(ProfileStepStatus.Skipped, provider.Reassert(new(ExampleThermalPresets.ProviderId, "silent")).Status);
        Assert.Equal(0, firmware.Writes);
        Assert.Equal(ProfileStepStatus.Applied, provider.Reassert(provider.PerformancePreset).Status);
        Assert.Equal((byte)1, firmware.Mode);

        var before = Enumerable.Range(0, 8).Select(i => Fake.S(2 * i, 30)).ToList();
        Assert.True(provider.Verify(before, Enumerable.Range(0, 10).Select(i => Fake.S(20 + 2 * i, 52)).ToList(), null).Recovered);
        Assert.False(provider.Verify(before, Enumerable.Range(0, 10).Select(i => Fake.S(20 + 2 * i, 31)).ToList(), null).Recovered);
        Assert.Null(provider.Verify(before, Enumerable.Range(0, 10).Select(i => Fake.S(20 + 2 * i, 1, util: 2)).ToList(), null).Recovered);
        Assert.Equal((61.0, "CPUZ"), provider.SocTemperature(new Dictionary<string, double> { ["CPUZ"] = 61, ["SKIN"] = 40 }));
    }
}
