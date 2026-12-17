using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;
using Xunit;

namespace SparkHelper.Tests;

public class ConfigTests
{
    static OriginalSettings FakeOriginals() => new()
    {
        Overlay = "balanced", CpuMaxAc = 100, CpuMaxDc = 100, BoostAc = BoostMode.Aggressive, BoostDc = BoostMode.Aggressive,
        LidAc = LidAction.Sleep, LidDc = LidAction.Sleep, CoolingAc = CoolingPolicy.Active, CoolingDc = CoolingPolicy.Passive,
        EppEAc = 30, EppEDc = 30, EppPAc = 45, EppPDc = 45, FreqMaxEAc = 0, FreqMaxEDc = 0, FreqMaxPAc = 0, FreqMaxPDc = 0,
    };

    [Fact]
    public void Defaults_HaveThreeUniqueProfilesWithSaneCaps()
    {
        var d = ModeProfile.Defaults();
        Assert.Equal(new[] { "Performance", "Efficient", "Battery Saver" }, d.Select(m => m.Name));
        Assert.All(d, m => Assert.False(string.IsNullOrWhiteSpace(m.Description)));
        Assert.All(d, m => Assert.InRange(m.GpuMaxClockMHz ?? 0, 0u, 3003u));
        Assert.All(d, m => Assert.InRange(m.EppAc ?? 0, 0u, 100u));
        Assert.Contains(d, m => m.Name == ModeProfile.DefaultModeName);
    }

    [Fact]
    public void FreshConfig_CapturesOriginalsAndIsCurrent()
    {
        var cfg = new AppConfig();
        Assert.True(AppConfig.Migrate(cfg, FakeOriginals));
        Assert.Equal(AppConfig.CurrentConfigVersion, cfg.ConfigVersion);
        Assert.NotNull(cfg.Originals);
        Assert.Equal(ModeProfile.DefaultModeName, cfg.CurrentMode);
        Assert.False(AppConfig.Migrate(cfg, FakeOriginals));   // idempotent
    }

    [Fact]
    public void V1Config_MigratesLegacyModesAndKeepsCustomOnes()
    {
        const string v1 = """
        {
          "CurrentMode": "Silent",
          "Modes": [
            { "Name": "Silent", "Overlay": "efficiency", "CpuMaxAc": 80, "CpuMaxDc": 70 },
            { "Name": "Balanced", "Overlay": "balanced", "CpuMaxAc": 100, "CpuMaxDc": 100 },
            { "Name": "Turbo", "Overlay": "performance", "CpuMaxAc": 100, "CpuMaxDc": 100 },
            { "Name": "My LLM", "Overlay": "performance", "CpuMaxAc": 100, "CpuMaxDc": 100, "GpuMaxClockMHz": 2100 }
          ],
          "Originals": { "Overlay": "balanced", "CpuMaxAc": 100, "CpuMaxDc": 100, "BoostAc": "Aggressive", "BoostDc": "Aggressive", "LidAc": "Sleep", "LidDc": "Sleep" }
        }
        """;
        var cfg = AppConfig.FromJson(v1);
        Assert.True(AppConfig.Migrate(cfg, FakeOriginals));
        Assert.Equal(AppConfig.CurrentConfigVersion, cfg.ConfigVersion);
        Assert.Equal(new[] { "Performance", "Efficient", "Battery Saver", "My LLM" }, cfg.Modes.Select(m => m.Name));
        Assert.Equal("Battery Saver", cfg.CurrentMode);                 // Silent -> Battery Saver
        Assert.Equal(2100u, cfg.Find("My LLM")!.GpuMaxClockMHz);         // custom profile untouched
        Assert.True(cfg.AutoSwitch);
        Assert.Equal(("Efficient", "Battery Saver"), (cfg.AcProfile, cfg.BatteryProfile));
        Assert.Equal(CoolingPolicy.Active, cfg.Originals!.CoolingAc);
    }

    [Fact]
    public void V5Config_GetsShortDescriptionsOnlyWhenUnedited()
    {
        var cfg = new AppConfig { ConfigVersion = 5, Originals = FakeOriginals(), Modes = ModeProfile.Defaults() };
        cfg.Find("Performance")!.Description = "Highest sustained performance, no caps";   // old default text
        cfg.Find("Efficient")!.Description = "my own words";                               // user edit
        AppConfig.Migrate(cfg, FakeOriginals);
        Assert.Equal("No caps, maximum boost", cfg.Find("Performance")!.Description);
        Assert.Equal("my own words", cfg.Find("Efficient")!.Description);
    }

    [Fact]
    public void V6Config_PerformanceGetsFirmwarePerformanceFanModeOnly()
    {
        var modes = ModeProfile.Defaults();
        foreach (var m in modes) m.FanMode = null;
        modes.Add(new ModeProfile { Name = "My LLM" });
        var cfg = new AppConfig { ConfigVersion = 6, Originals = FakeOriginals(), Modes = modes };
        Assert.True(AppConfig.Migrate(cfg, FakeOriginals));
        Assert.Equal(SparkHelper.Core.Platform.FirmwareThermal.Performance, cfg.Find("Performance")!.FanMode);
        Assert.Null(cfg.Find("Efficient")!.FanMode);
        Assert.Null(cfg.Find("My LLM")!.FanMode);

        // Round-trips as a readable string.
        var json = cfg.ToJson();
        Assert.Contains("\"FanMode\": \"Performance\"", json);
        Assert.Equal(SparkHelper.Core.Platform.FirmwareThermal.Performance, AppConfig.FromJson(json).Find("Performance")!.FanMode);
    }

    [Theory]
    [InlineData("Quiet", "quiet", FirmwareThermal.Quiet)]
    [InlineData("Adaptive", "adaptive", FirmwareThermal.Adaptive)]
    public void LegacyFanModeNormalizesToAnHpSelection(string legacy, string id, FirmwareThermal expected)
    {
        var cfg = AppConfig.FromJson($$"""
            { "ConfigVersion": 9, "Modes": [{ "Name": "Efficient", "FanMode": "{{legacy}}" }] }
            """);
        var profile = cfg.Find("Efficient")!;
        var selection = new ThermalPresetSelection("hp", id);
        Assert.Equal(selection, profile.ThermalPreset);
        Assert.Equal(expected, profile.FanMode);

        string json = cfg.ToJson();
        Assert.Contains($"\"FanMode\": \"{legacy}\"", json);
        Assert.Equal(selection, AppConfig.FromJson(json).Find("Efficient")!.ThermalPreset);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void ExplicitThermalSelectionWinsAndRoundTrips(bool legacyFirst, bool useLocalDefault)
    {
        const string legacy = "\"FanMode\": \"Performance\"";
        string scoped = useLocalDefault
            ? "\"ThermalPreset\": null"
            : "\"ThermalPreset\": { \"ProviderId\": \"FutureOEM\", \"PresetId\": \"boost-2027\" }";
        string fields = legacyFirst ? $"{legacy}, {scoped}" : $"{scoped}, {legacy}";
        var cfg = AppConfig.FromJson($$"""{ "Modes": [{ "Name": "Efficient", {{fields}} }] }""");
        var expected = useLocalDefault ? null : new ThermalPresetSelection("FutureOEM", "boost-2027");
        Assert.Equal(expected, cfg.Find("Efficient")!.ThermalPreset);
        Assert.Null(cfg.Find("Efficient")!.FanMode);

        string json = cfg.ToJson();
        Assert.DoesNotContain("\"FanMode\"", json);
        Assert.Equal(expected, AppConfig.FromJson(json).Find("Efficient")!.ThermalPreset);
    }

    [Fact]
    public void MigrationPreservesForeignThermalSelectionInTheBuiltInPerformanceProfile()
    {
        var selection = new ThermalPresetSelection("fixture", "performance");
        var cfg = new AppConfig { ConfigVersion = 6, Originals = FakeOriginals() };
        var profile = cfg.Find("Performance")!;
        profile.ThermalPreset = selection;

        Assert.True(AppConfig.Migrate(cfg, FakeOriginals));
        Assert.Equal(selection, profile.ThermalPreset);
        Assert.Null(profile.FanMode);

        profile.FanMode = FirmwareThermal.Balanced;
        Assert.Equal(new ThermalPresetSelection("hp", "balanced"), profile.ThermalPreset);
        profile.FanMode = null;
        Assert.Null(profile.ThermalPreset);
    }

    [Theory]
    [InlineData("performance", SparkHelper.Core.Platform.FirmwareThermal.Performance)]
    [InlineData(" Quiet ", SparkHelper.Core.Platform.FirmwareThermal.Quiet)]
    [InlineData("default", SparkHelper.Core.Platform.FirmwareThermal.Adaptive)]
    [InlineData("cool", SparkHelper.Core.Platform.FirmwareThermal.Cool)]
    public void FanModeWordsParse(string word, SparkHelper.Core.Platform.FirmwareThermal expected) =>
        Assert.Equal(expected, SparkHelper.Core.Platform.HpThermalProfile.Parse(word));

    [Fact]
    public void FanModeValuesMatchHpThermalProfileCodes()
    {
        // HP WMI 0x4C codes; the firmware maps them to EC register 0x95 values 1/0/2/3/8.
        Assert.Equal(new[] { 0, 1, 2, 3, 5 }, Enum.GetValues<SparkHelper.Core.Platform.FirmwareThermal>().Select(v => (int)v));
        Assert.Throws<ArgumentException>(() => SparkHelper.Core.Platform.HpThermalProfile.Parse("turbo"));
    }

    [Fact]
    public void AutoSwitchTargets_AreRepairedWhenProfileDeleted()
    {
        var cfg = new AppConfig { ConfigVersion = AppConfig.CurrentConfigVersion, Originals = FakeOriginals(), Modes = ModeProfile.Defaults(), AcProfile = "Gone", BatteryProfile = "Also gone" };
        Assert.True(AppConfig.Migrate(cfg, FakeOriginals));
        Assert.Equal("Efficient", cfg.AcProfile);
        Assert.Equal("Efficient", cfg.BatteryProfile);
    }

    [Fact]
    public void ProfileFor_FollowsPowerSource()
    {
        var cfg = new AppConfig { AcProfile = "Performance", BatteryProfile = "Battery Saver" };
        Assert.Equal("Performance", cfg.ProfileFor(true));
        Assert.Equal("Battery Saver", cfg.ProfileFor(false));
    }

    [Fact]
    public void JsonRoundTrip_PreservesNewFields()
    {
        var cfg = new AppConfig { HoverBall = true, HoverBallX = 10, HoverBallY = 20, AutoRefreshRate = true, Suspended = true, LidKeepOn = true };
        var back = AppConfig.FromJson(cfg.ToJson());
        Assert.True(back.HoverBall);
        Assert.Equal((10, 20), (back.HoverBallX, back.HoverBallY));
        Assert.True(back.AutoRefreshRate);
        Assert.True(back.Suspended);
        Assert.True(back.LidKeepOn);
    }

    [Fact]
    public void DashboardPinIsOptInAndPositionSupportsNegativeCoordinates()
    {
        var old = AppConfig.FromJson("""{"ConfigVersion":9}""");
        Assert.False(old.AlwaysOnTop);
        Assert.Null(old.DashboardLocation);

        var cfg = new AppConfig { AlwaysOnTop = true, DashboardLocation = new(-1040, -40) };
        var back = AppConfig.FromJson(cfg.ToJson());
        Assert.True(back.AlwaysOnTop);
        Assert.Equal(cfg.DashboardLocation, back.DashboardLocation);
    }

    [Fact]
    public void V7OriginalsCapturedAfterAProfile_AreReplacedByWindowsDefaults()
    {
        // Captured while Efficient was active (EPP 25/40, 3000/2600 MHz): restoring those kept Efficient's caps.
        var o = new OriginalSettings { LidAc = LidAction.DoNothing, LidDc = LidAction.DoNothing, Overlay = "performance",
            BoostAc = BoostMode.Aggressive, BoostDc = BoostMode.EfficientAggressive, CoolingAc = CoolingPolicy.Active, CoolingDc = CoolingPolicy.Active,
            EppEAc = 25, EppEDc = 40, EppPAc = 25, EppPDc = 40, FreqMaxEAc = 3000, FreqMaxEDc = 2600, FreqMaxPAc = 3000, FreqMaxPDc = 2600 };
        var cfg = new AppConfig { ConfigVersion = 7, Originals = o, Modes = ModeProfile.Defaults() };
        (uint, uint)? Defaults(string g) => g switch
        {
            "36687f9e-e3a5-4dbf-b1dc-15eb381c6863" or "36687f9e-e3a5-4dbf-b1dc-15eb381c6864" => (33u, 50u),
            "be337238-0d82-4146-a960-4f3749d470c7" => (2u, 2u),
            "94d3a615-a899-4ac5-ae2b-e4d8f634367f" => (1u, 0u),
            _ => (0u, 0u),
        };
        Assert.True(AppConfig.Migrate(cfg, FakeOriginals, Defaults));
        Assert.Equal((33u, 50u, 33u, 50u), (o.EppEAc, o.EppEDc, o.EppPAc, o.EppPDc));
        Assert.Equal((0u, 0u, 0u, 0u), (o.FreqMaxEAc, o.FreqMaxEDc, o.FreqMaxPAc, o.FreqMaxPDc));
        Assert.Equal((BoostMode.Aggressive, BoostMode.Aggressive), (o.BoostAc, o.BoostDc));
        Assert.Equal((CoolingPolicy.Active, CoolingPolicy.Passive), (o.CoolingAc, o.CoolingDc));
        Assert.Equal((LidAction.DoNothing, "performance"), (o.LidAc, o.Overlay));   // user choices kept
    }

    [Fact]
    public void V7RealOriginals_AreKept()
    {
        var o = new OriginalSettings { EppEAc = 33, EppEDc = 50, EppPAc = 33, EppPDc = 50, FreqMaxEAc = 0, FreqMaxEDc = 0, FreqMaxPAc = 0, FreqMaxPDc = 0 };
        var cfg = new AppConfig { ConfigVersion = 7, Originals = o, Modes = ModeProfile.Defaults() };
        AppConfig.Migrate(cfg, FakeOriginals, _ => throw new InvalidOperationException("must not be read"));
        Assert.Equal((33u, 50u, 0u), (o.EppPAc, o.EppPDc, o.FreqMaxPAc));
    }

    [Fact]
    public void OldConfigWithHelperStateStillLoads()
    {
        // Before helper-state.json, config.json carried the helper's last GPU cap; it is now ignored.
        var cfg = AppConfig.FromJson("""{ "CurrentMode": "Performance", "GpuCapApplied": { "Mhz": 1500, "At": "2026-01-02T00:00:00" } }""");
        Assert.Equal("Performance", cfg.CurrentMode);
    }

    [Fact]
    public void AddProfile_CopiesTheCurrentProfileUnderTheNewName()
    {
        var cfg = new AppConfig { CurrentMode = "Performance" };
        var p = cfg.AddProfile("  Render  ");
        var perf = cfg.Find("Performance")!;
        Assert.Equal("Render", p.Name);
        Assert.Same(p, cfg.Find("render"));
        Assert.Equal("Render", cfg.Modes[^1].Name);
        Assert.Equal("Copy of Performance", p.Description);
        Assert.Equal(perf.Overlay, p.Overlay);
        Assert.Equal(perf.EppAc, p.EppAc);
        Assert.Equal(perf.CpuFreqMaxAc, p.CpuFreqMaxAc);
        Assert.Equal(perf.GpuMaxClockMHz, p.GpuMaxClockMHz);
        Assert.NotNull(p.ThermalPreset);
        Assert.Equal(perf.ThermalPreset, p.ThermalPreset);
        p.EppAc = 50;
        Assert.Equal(0u, perf.EppAc);   // an independent copy
    }

    [Fact]
    public void AddProfile_CopiesANamedSource()
    {
        var cfg = new AppConfig();
        var p = cfg.AddProfile("Quiet desk", from: "battery saver");
        var saver = cfg.Find("Battery Saver")!;
        Assert.Equal(saver.CpuFreqMaxAc, p.CpuFreqMaxAc);
        Assert.Equal(saver.GpuMaxClockMHz, p.GpuMaxClockMHz);
        Assert.Equal(4, cfg.Modes.Count);
        Assert.Throws<ArgumentException>(() => cfg.AddProfile("Other", from: "Nope"));
        Assert.Equal(4, cfg.Modes.Count);
        Assert.Equal(AppConfig.MaxProfileNameLength, cfg.AddProfile(new string('x', AppConfig.MaxProfileNameLength)).Name.Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("efficient")]
    [InlineData(" Battery Saver ")]
    [InlineData("--from")]
    [InlineData("tab\tname")]
    [InlineData("0123456789012345678901234567890123456789x")]
    public void AddProfile_RejectsBadNames(string name)
    {
        var cfg = new AppConfig();
        Assert.Throws<ArgumentException>(() => cfg.AddProfile(name));
        Assert.Equal(3, cfg.Modes.Count);
    }

    [Fact]
    public void RemoveProfile_MovesAutoSwitchAssignmentsBackToBuiltIns()
    {
        var cfg = new AppConfig();
        cfg.AddProfile("Desk", from: "Performance");
        cfg.AddProfile("Travel", from: "Battery Saver");
        cfg.AcProfile = "Desk";
        cfg.BatteryProfile = "Desk";
        Assert.Equal("Desk", cfg.RemoveProfile("desk").Name);
        Assert.Null(cfg.Find("Desk"));
        Assert.NotNull(cfg.Find("Travel"));
        Assert.Equal(ModeProfile.DefaultModeName, cfg.AcProfile);
        Assert.Equal("Battery Saver", cfg.BatteryProfile);
        Assert.Equal(ModeProfile.DefaultModeName, cfg.CurrentMode);
    }

    [Fact]
    public void RemoveProfile_RefusesBuiltInsTheProfileInEffectAndUnknownNames()
    {
        var cfg = new AppConfig();
        cfg.AddProfile("Desk");
        cfg.CurrentMode = "Desk";
        Assert.True(AppConfig.IsBuiltIn("performance"));
        Assert.False(AppConfig.IsBuiltIn("Desk"));
        Assert.Throws<ArgumentException>(() => cfg.RemoveProfile("Performance"));
        Assert.Throws<ArgumentException>(() => cfg.RemoveProfile("Desk"));
        Assert.Throws<ArgumentException>(() => cfg.RemoveProfile("Nope"));
        Assert.Equal(4, cfg.Modes.Count);

        // After an exit or a restore Windows defaults are in effect, so the remembered profile can go.
        cfg.Suspended = true;
        cfg.RemoveProfile("Desk");
        Assert.Equal(ModeProfile.DefaultModeName, cfg.CurrentMode);
        Assert.Equal(3, cfg.Modes.Count);
    }

    [Fact]
    public void RemoveProfile_KeepsTheLastProfile()
    {
        var cfg = new AppConfig { Modes = [new ModeProfile { Name = "Only" }], CurrentMode = "Only", Suspended = true };
        Assert.Throws<ArgumentException>(() => cfg.RemoveProfile("Only"));
        Assert.Single(cfg.Modes);
    }

    [Fact]
    public void CustomProfile_SurvivesASaveAndMigration()
    {
        var cfg = new AppConfig();
        AppConfig.Migrate(cfg, FakeOriginals);
        var p = cfg.AddProfile("Render", from: "Performance");
        p.GpuMaxClockMHz = 2400;
        cfg.AcProfile = "Render";
        var back = AppConfig.FromJson(cfg.ToJson());
        Assert.False(AppConfig.Migrate(back, FakeOriginals));
        Assert.Equal(2400u, back.Find("Render")!.GpuMaxClockMHz);
        Assert.Equal(cfg.Find("Performance")!.ThermalPreset, back.Find("Render")!.ThermalPreset);
        Assert.Equal("Render", back.AcProfile);
    }

    [Theory]
    [InlineData(LidAction.DoNothing, LidAction.Sleep)]   // a first-run capture of "Do nothing" must not stick forever
    [InlineData(null, LidAction.Sleep)]
    [InlineData(LidAction.Sleep, LidAction.Sleep)]
    [InlineData(LidAction.Hibernate, LidAction.Hibernate)]
    [InlineData(LidAction.ShutDown, LidAction.ShutDown)]
    public void LidKeepOnOff_NeverLeavesTheLidDoingNothing(LidAction? original, LidAction expected) =>
        Assert.Equal(expected, OriginalSettings.LidWhenNotKeptOn(original));

    [Fact]
    public void OnlyANewConfigAsksForTheWelcome()
    {
        var fresh = new AppConfig();
        Assert.True(AppConfig.Migrate(fresh, FakeOriginals, freshConfig: true));
        Assert.True(fresh.ShowWelcome);

        // A config from before the welcome existed, and one whose flag an older build dropped on a save: no dialog.
        var existing = new AppConfig { ConfigVersion = 9, Originals = FakeOriginals(), Modes = ModeProfile.Defaults() };
        AppConfig.Migrate(existing, FakeOriginals);
        Assert.False(existing.ShowWelcome);
        Assert.False(AppConfig.FromJson(existing.ToJson()).ShowWelcome);
    }

    [Theory]
    [InlineData(10, 0)]    // the old default, saved in every config: the pause is now off unless chosen
    [InlineData(30, 30)]   // a rate the user set stays
    [InlineData(0, 0)]
    public void MigrationTurnsTheDefaultChargerPauseOff(double saved, double after)
    {
        var cfg = new AppConfig { ConfigVersion = 9, Originals = FakeOriginals(), Modes = ModeProfile.Defaults() };
        cfg.Sustained.ChargerPauseW = saved;
        Assert.True(AppConfig.Migrate(cfg, FakeOriginals));
        Assert.Equal(AppConfig.CurrentConfigVersion, cfg.ConfigVersion);
        Assert.Equal(after, cfg.Sustained.ChargerPauseW);
        // Already migrated: a pause of 10 W chosen afterwards is left alone.
        var chosen = new AppConfig { ConfigVersion = AppConfig.CurrentConfigVersion, Originals = FakeOriginals(), Modes = ModeProfile.Defaults() };
        chosen.Sustained.ChargerPauseW = 10;
        AppConfig.Migrate(chosen, FakeOriginals);
        Assert.Equal(10, chosen.Sustained.ChargerPauseW);
    }

    [Fact]
    public void SettingsFromANewerBuildSurviveASave()
    {
        // The tuning helper is an older copy of spark.exe. When it saved the config, settings it did not know were
        // dropped and came back as their defaults (2026-12: the charger pause turned itself on again).
        const string json = """
            {"ConfigVersion":99,"FutureSwitch":true,"FutureList":[1,2],
             "Sustained":{"ChargerPauseW":0,"FutureGuardW":42},
             "Modes":[{"Name":"Performance","FutureKnob":"x"}]}
            """;
        var saved = AppConfig.FromJson(AppConfig.FromJson(json).ToJson());
        using var doc = System.Text.Json.JsonDocument.Parse(saved.ToJson());
        var root = doc.RootElement;
        Assert.True(root.GetProperty("FutureSwitch").GetBoolean());
        Assert.Equal(2, root.GetProperty("FutureList").GetArrayLength());
        Assert.Equal(42, root.GetProperty("Sustained").GetProperty("FutureGuardW").GetInt32());
        Assert.Equal("x", root.GetProperty("Modes")[0].GetProperty("FutureKnob").GetString());
        Assert.Equal(99, root.GetProperty("ConfigVersion").GetInt32());
    }

    [Fact]
    public void UnloadableConfig_IsCopiedAsideBeforeTheDefaultsReplaceIt()
    {
        string dir = Directory.CreateTempSubdirectory("SparkHelper-config-").FullName;
        try
        {
            string path = Path.Combine(dir, "config.json");
            string corrupt = AppConfig.CorruptCopyPath(path);
            Assert.Equal(path + ".corrupt", corrupt);

            Assert.Null(AppConfig.ReadFile(path));   // no file: nothing to keep
            Assert.False(File.Exists(corrupt));

            File.WriteAllText(path, """{"CurrentMode":"Mine","Modes":[""");
            Assert.Null(AppConfig.ReadFile(path));
            Assert.Equal("""{"CurrentMode":"Mine","Modes":[""", File.ReadAllText(corrupt));

            // One copy, replaced by the next unloadable file instead of piling up.
            File.WriteAllText(path, "not json");
            Assert.Null(AppConfig.ReadFile(path));
            Assert.Equal("not json", File.ReadAllText(corrupt));
            Assert.Equal(2, Directory.GetFiles(dir).Length);

            // A good file loads and leaves the last copy alone.
            File.WriteAllText(path, """{"CurrentMode":"Mine"}""");
            Assert.Equal("Mine", AppConfig.ReadFile(path)!.CurrentMode);
            Assert.Equal("not json", File.ReadAllText(corrupt));
        }
        finally { Directory.Delete(dir, true); }
    }
}
