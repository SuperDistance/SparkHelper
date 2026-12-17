using System.Text.Json;
using SparkHelper.Cli;
using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;
using Xunit;

namespace SparkHelper.Tests;

/// <summary>Tests that swap Console.Out: they run on their own, never next to a test that writes to the console.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ConsoleCollection
{
    public const string Name = "Console output";

    /// <summary>Runs <paramref name="run"/> and returns its exit code and everything it wrote to standard output.</summary>
    public static async Task<(int Exit, string Output)> Capture(Func<Task<int>> run)
    {
        var original = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        try { return (await run(), output.ToString()); }
        finally { Console.SetOut(original); }
    }
}

/// <summary>
/// `spark settings`: the JSON envelope, the schema scripts read, the exit codes, and how a patch is checked. Only the
/// commands that never load or save config.json run end to end; patches are applied to an in-memory config.
/// </summary>
[Collection(ConsoleCollection.Name)]
public class CliSettingsTests
{
    // Only arguments that end in the schema or in a usage error: get, set, apply, new and delete read or write the
    // user's real config.json.
    static async Task<(int Exit, JsonElement Reply)> Run(params string[] args)
    {
        var (exit, output) = await ConsoleCollection.Capture(() => SettingsCommand.RunAsync(args));
        using var doc = JsonDocument.Parse(output);
        return (exit, doc.RootElement.Clone());
    }

    static string[] Names(JsonElement obj) => obj.EnumerateObject().Select(p => p.Name).ToArray();

    [Theory]
    [InlineData]
    [InlineData("schema")]
    public async Task SchemaIsTheDefaultAndComesInTheVersionedEnvelope(params string[] args)
    {
        var (exit, reply) = await Run(args);
        Assert.Equal(0, exit);
        Assert.Equal(["schemaVersion", "command", "status", "data"], Names(reply));
        Assert.Equal(1, reply.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("schema", reply.GetProperty("command").GetString());
        Assert.Equal("ok", reply.GetProperty("status").GetString());
        Assert.Equal(["commands", "setInput", "preferences", "profile"], Names(reply.GetProperty("data")));
        Assert.Equal(["get", "set", "apply", "new", "delete"], Names(reply.GetProperty("data").GetProperty("commands")));
    }

    [Fact]
    public async Task SchemaListsEveryPreferenceAndProfileSettingByItsJsonName()
    {
        var data = (await Run("schema")).Reply.GetProperty("data");
        Assert.Equal(
            ["autoSwitch", "acProfile", "batteryProfile", "autoRefreshRate", "hoverBall", "alwaysOnTop", "hoverBallView", "stallAlerts",
             "showOsd", "checkForUpdates", "keepDisplayOnGpuBusy", "noSleepOnGpuBusy", "gpuFirst"],
            Names(data.GetProperty("preferences")));
        Assert.Equal(
            ["overlay", "cpuMaxAc", "cpuMaxDc", "boostAc", "boostDc", "coolingAc", "coolingDc", "eppAc", "eppDc", "cpuFreqMaxAc",
             "cpuFreqMaxDc", "gpuMaxClockMHz", "fanMode", "thermalPreset", "batteryBoost"],
            Names(data.GetProperty("profile")));
        foreach (var field in data.GetProperty("preferences").EnumerateObject().Concat(data.GetProperty("profile").EnumerateObject()))
        {
            Assert.Contains(field.Value.GetProperty("type").GetString(), new[] { "boolean", "string", "integer", "object" });
            Assert.False(string.IsNullOrWhiteSpace(field.Value.GetProperty("description").GetString()), field.Name);
        }
    }

    [Fact]
    public async Task SchemaGivesChoicesInCamelCaseAndNumberRangesWithNullability()
    {
        var profile = (await Run("schema")).Reply.GetProperty("data").GetProperty("profile");
        string[] Values(string name) => profile.GetProperty(name).GetProperty("values").EnumerateArray().Select(v => v.GetString()!).ToArray();

        Assert.Equal(["efficiency", "balanced", "performance"], Values("overlay"));
        Assert.False(profile.GetProperty("overlay").GetProperty("nullable").GetBoolean());
        Assert.Equal(["disabled", "enabled", "aggressive", "efficientEnabled", "efficientAggressive", "aggressiveAtGuaranteed",
            "efficientAggressiveAtGuaranteed"], Values("boostAc"));
        Assert.True(profile.GetProperty("boostAc").GetProperty("nullable").GetBoolean());
        Assert.Equal(["passive", "active"], Values("coolingDc"));
        Assert.Equal(["balanced", "performance", "cool", "quiet", "adaptive"], Values("fanMode"));

        var cpuMax = profile.GetProperty("cpuMaxAc");
        Assert.Equal(("integer", 5u, 100u, false),
            (cpuMax.GetProperty("type").GetString(), cpuMax.GetProperty("minimum").GetUInt32(), cpuMax.GetProperty("maximum").GetUInt32(),
             cpuMax.GetProperty("nullable").GetBoolean()));
        var epp = profile.GetProperty("eppDc");
        Assert.Equal((0u, 100u, true), (epp.GetProperty("minimum").GetUInt32(), epp.GetProperty("maximum").GetUInt32(), epp.GetProperty("nullable").GetBoolean()));
        Assert.Equal(uint.MaxValue, profile.GetProperty("gpuMaxClockMHz").GetProperty("maximum").GetUInt32());

        var preset = profile.GetProperty("thermalPreset");
        Assert.Equal(["providerId", "presetId"], preset.GetProperty("required").EnumerateArray().Select(v => v.GetString()));
        Assert.False(preset.GetProperty("additionalProperties").GetBoolean());

        var view = (await Run("schema")).Reply.GetProperty("data").GetProperty("preferences").GetProperty("hoverBallView");
        Assert.Equal(["all", "cycle", "total", "cpu", "gpu"], view.GetProperty("values").EnumerateArray().Select(v => v.GetString()));
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("Schema")]             // subcommands are case-sensitive
    [InlineData("schema", "--all")]    // no extra arguments
    public async Task AnUnknownSubcommandIsInvalidInputWithExitCode2(params string[] args)
    {
        var (exit, reply) = await Run(args);
        Assert.Equal(2, exit);
        Assert.Equal(1, reply.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(args[0], reply.GetProperty("command").GetString());
        Assert.Equal("invalidInput", reply.GetProperty("status").GetString());
        Assert.StartsWith("Use settings schema, get, set", reply.GetProperty("data").GetProperty("error").GetString());
    }

    // ---- patches, applied to an in-memory config (the same code `settings set` runs inside AppConfig.Update)

    static AppConfig Config() => new() { Modes = ModeProfile.Defaults() };

    static AppConfig Patch(string json, string? profile = null, AppConfig? config = null)
    {
        config ??= Config();
        using var doc = JsonDocument.Parse(json);
        SettingsCommand.ApplyPatch(config, profile, doc.RootElement);
        return config;
    }

    static string Rejected(string json, string? profile = null) =>
        Assert.Throws<ArgumentException>(() => Patch(json, profile)).Message;

    [Fact]
    public void APreferencePatchSetsOnlyTheNamedFields()
    {
        var before = Config();
        var after = Patch("""{ "autoSwitch": false, "hoverBall": true, "hoverBallView": "GPU", "acProfile": "battery saver" }""");
        Assert.False(after.AutoSwitch);
        Assert.True(after.HoverBall);
        Assert.Equal(HoverBallView.Gpu, after.HoverBallView);   // choices ignore case
        Assert.Equal("Battery Saver", after.AcProfile);         // stored under the profile's own spelling
        Assert.Equal(before.BatteryProfile, after.BatteryProfile);
        Assert.Equal(before.ShowOsd, after.ShowOsd);
    }

    [Fact]
    public void AProfilePatchSetsThatProfileOnly()
    {
        var config = Patch("""
            { "overlay": "Performance", "cpuMaxAc": 5, "cpuMaxDc": 100, "boostAc": "efficientAggressive", "boostDc": null,
              "coolingAc": "passive", "eppAc": 0, "eppDc": null, "cpuFreqMaxAc": 0, "gpuMaxClockMHz": 2100, "batteryBoost": false }
            """, "efficient");
        var p = config.Find("Efficient")!;
        Assert.Equal("performance", p.Overlay);
        Assert.Equal((5u, 100u), (p.CpuMaxAc, p.CpuMaxDc));
        Assert.Equal(BoostMode.EfficientAggressive, p.BoostAc);
        Assert.Null(p.BoostDc);
        Assert.Equal(CoolingPolicy.Passive, p.CoolingAc);
        Assert.Equal(0u, p.EppAc);
        Assert.Null(p.EppDc);
        Assert.Equal(0u, p.CpuFreqMaxAc);
        Assert.Equal(2100u, p.GpuMaxClockMHz);
        Assert.False(p.BatteryBoost);
        Assert.Equal(ModeProfile.Defaults().Single(d => d.Name == "Performance").GpuMaxClockMHz, config.Find("Performance")!.GpuMaxClockMHz);
    }

    [Fact]
    public void FanModeAndThermalPresetBothSelectTheFirmwarePreset()
    {
        var p = Patch("""{ "fanMode": "performance" }""", "Efficient").Find("Efficient")!;
        Assert.Equal(new ThermalPresetSelection(HpThermalPresets.ProviderId, "performance"), p.ThermalPreset);

        p = Patch("""{ "thermalPreset": { "providerId": "HP", "presetId": "Quiet" } }""", "Efficient").Find("Efficient")!;
        Assert.Equal(new ThermalPresetSelection(HpThermalPresets.ProviderId, "quiet"), p.ThermalPreset);   // normalized

        p = Patch("""{ "thermalPreset": null }""", "Performance").Find("Performance")!;
        Assert.Null(p.ThermalPreset);
    }

    [Theory]
    [InlineData("""{ "autoSwitch": 1 }""", "Setting 'autoSwitch' expects a JSON boolean.")]
    [InlineData("""{ "autoSwitch": "true" }""", "Setting 'autoSwitch' expects a JSON boolean.")]
    [InlineData("""{ "hoverBallView": null }""", "Setting 'hoverBallView' expects one of all, cycle, total, cpu, gpu.")]
    [InlineData("""{ "acProfile": 3 }""", "Setting 'acProfile' expects a profile name.")]
    [InlineData("""{ "acProfile": "Nope" }""", "No profile named 'Nope'. Run settings get for available profiles.")]
    [InlineData("""{ "AutoSwitch": true }""", "Unknown setting 'AutoSwitch' for this scope. Run settings schema.")]   // names are case-sensitive
    [InlineData("""{ "cpuMaxAc": 50 }""", "Unknown setting 'cpuMaxAc' for this scope. Run settings schema.")]       // a profile field without --profile
    [InlineData("""{ "showOsd": true, "showOsd": false }""", "Setting 'showOsd' is repeated.")]
    [InlineData("{}", "The settings patch is empty.")]
    [InlineData("[]", "The settings patch must be a JSON object.")]
    [InlineData("true", "The settings patch must be a JSON object.")]
    public void ABadPreferencePatchIsRejectedWithItsReason(string json, string message) => Assert.Equal(message, Rejected(json));

    [Theory]
    [InlineData("""{ "cpuMaxAc": 4 }""", "Setting 'cpuMaxAc' expects an integer from 5 to 100.")]
    [InlineData("""{ "cpuMaxAc": 101 }""", "Setting 'cpuMaxAc' expects an integer from 5 to 100.")]
    [InlineData("""{ "cpuMaxDc": null }""", "Setting 'cpuMaxDc' expects an integer from 5 to 100.")]
    [InlineData("""{ "eppAc": 50.5 }""", "Setting 'eppAc' expects an integer from 0 to 100 or null.")]
    [InlineData("""{ "eppAc": -1 }""", "Setting 'eppAc' expects an integer from 0 to 100 or null.")]
    [InlineData("""{ "eppAc": "50" }""", "Setting 'eppAc' expects an integer from 0 to 100 or null.")]
    [InlineData("""{ "overlay": "unknown" }""", "Setting 'overlay' expects one of efficiency, balanced, performance.")]
    [InlineData("""{ "overlay": null }""", "Setting 'overlay' expects one of efficiency, balanced, performance.")]
    [InlineData("""{ "coolingAc": "on" }""", "Setting 'coolingAc' expects one of passive, active, or null.")]
    [InlineData("""{ "batteryBoost": "yes" }""", "Setting 'batteryBoost' expects a JSON boolean.")]
    [InlineData("""{ "autoSwitch": true }""", "Unknown setting 'autoSwitch' for this scope. Run settings schema.")]
    [InlineData("""{ "fanMode": "cool", "thermalPreset": null }""", "Set either 'fanMode' or 'thermalPreset' in a profile patch.")]
    [InlineData("""{ "thermalPreset": "hp:quiet" }""",
        "Setting 'thermalPreset' expects a JSON object with string providerId and presetId fields, or null.")]
    [InlineData("""{ "thermalPreset": { "providerId": "hp", "presetId": "quiet", "extra": 1 } }""",
        "Setting 'thermalPreset' expects a JSON object with string providerId and presetId fields, or null.")]
    [InlineData("""{ "thermalPreset": { "providerId": "hp", "presetId": "turbo" } }""",
        "Unknown thermal preset 'hp:turbo'. Run settings get for local choices.")]
    public void ABadProfilePatchIsRejectedWithItsReason(string json, string message) => Assert.Equal(message, Rejected(json, "Performance"));

    [Fact]
    public void APatchForAProfileThatDoesNotExistIsRejected() =>
        Assert.Equal("No profile named 'Gaming'. Run settings get for available profiles.", Rejected("""{ "cpuMaxAc": 50 }""", "Gaming"));
}
