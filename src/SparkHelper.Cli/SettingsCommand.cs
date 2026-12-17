using System.Text.Json;
using System.Text.Json.Serialization;
using SparkHelper.Core;
using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;
using SparkHelper.Core.Service;

namespace SparkHelper.Cli;

internal static class SettingsCommand
{
    const int SchemaVersion = 1;
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        WriteIndented = true,
    };

    sealed record Field<T>(string Name, Func<T, object?> Read, Action<T, JsonElement> Write, object Schema);

    static readonly Field<AppConfig>[] Preferences =
    [
        Boolean<AppConfig>("autoSwitch", c => c.AutoSwitch, (c, v) => c.AutoSwitch = v,
            "Use the assigned AC or battery profile on power-source changes."),
        ProfileName("acProfile", c => c.AcProfile, (c, v) => c.AcProfile = v),
        ProfileName("batteryProfile", c => c.BatteryProfile, (c, v) => c.BatteryProfile = v),
        Boolean<AppConfig>("autoRefreshRate", c => c.AutoRefreshRate, (c, v) => c.AutoRefreshRate = v,
            "Allow future profile applies to change display refresh rate. Display transitions may cause driver stalls."),
        Boolean<AppConfig>("hoverBall", c => c.HoverBall, (c, v) => c.HoverBall = v, "Show the floating sensor display."),
        Boolean<AppConfig>("alwaysOnTop", c => c.AlwaysOnTop, (c, v) => c.AlwaysOnTop = v, "Keep the SparkHelper dashboard above other desktop windows."),
        Choice<AppConfig, HoverBallView>("hoverBallView", c => c.HoverBallView, (c, v) => c.HoverBallView = v!.Value,
            "Hover ball content: all (total + CPU + GPU), cycle (rotates every 3 s), or a single reading. Total is system draw on battery and CPU+GPU+NPU on AC.",
            nullable: false),
        Boolean<AppConfig>("stallAlerts", c => c.StallAlerts, (c, v) => c.StallAlerts = v, "Show display-driver stall alerts."),
        Boolean<AppConfig>("showOsd", c => c.ShowOsd, (c, v) => c.ShowOsd = v, "Show on-screen profile notices."),
        Boolean<AppConfig>("checkForUpdates", c => c.CheckForUpdates, (c, v) => c.CheckForUpdates = v,
            "Ask GitHub at start and once a day whether a newer release exists. Installing one always needs a click."),
        Boolean<AppConfig>("keepDisplayOnGpuBusy", c => c.KeepDisplayOnGpuBusy, (c, v) => c.KeepDisplayOnGpuBusy = v,
            "Keep the display on while the GPU is busy (the tray app holds a display-required request). Waking the screen under full CUDA load can hang the NVIDIA display driver (bug check 0x19C)."),
        Boolean<AppConfig>("noSleepOnGpuBusy", c => c.NoSleepOnGpuBusy, (c, v) => c.NoSleepOnGpuBusy = v,
            "On AC while the GPU is busy, make the power button and lid do nothing (AC values only; restored when the GPU is idle, on exit, or after a crash). A standby under CUDA load hung Windows (bug check 0x14F)."),
        Boolean<AppConfig>("gpuFirst", c => c.GpuFirst, (c, v) => c.GpuFirst = v,
            "While the GPU is busy, set the CPU's energy preference to 100 so the GPU gets more of the SoC power budget the two share (restored after a minute of GPU idle, on exit, or after a crash)."),
    ];

    static readonly Field<ModeProfile>[] ProfileFields =
    [
        Choice<ModeProfile, PowerOverlay>("overlay", p => PowerControl.ParseOverlay(p.Overlay),
            (p, v) => p.Overlay = v!.Value.ToString().ToLowerInvariant(), "Windows power mode.", [PowerOverlay.Efficiency, PowerOverlay.Balanced, PowerOverlay.Performance], nullable: false),
        Number("cpuMaxAc", p => p.CpuMaxAc, (p, v) => p.CpuMaxAc = v!.Value, "Maximum CPU state in percent on AC.", 5, 100, nullable: false),
        Number("cpuMaxDc", p => p.CpuMaxDc, (p, v) => p.CpuMaxDc = v!.Value, "Maximum CPU state in percent on battery.", 5, 100, nullable: false),
        Choice<ModeProfile, BoostMode>("boostAc", p => p.BoostAc, (p, v) => p.BoostAc = v, "CPU boost on AC. Null restores the captured value."),
        Choice<ModeProfile, BoostMode>("boostDc", p => p.BoostDc, (p, v) => p.BoostDc = v, "CPU boost on battery. Null restores the captured value."),
        Choice<ModeProfile, CoolingPolicy>("coolingAc", p => p.CoolingAc, (p, v) => p.CoolingAc = v, "Windows cooling policy on AC. Null restores the captured value."),
        Choice<ModeProfile, CoolingPolicy>("coolingDc", p => p.CoolingDc, (p, v) => p.CoolingDc = v, "Windows cooling policy on battery. Null restores the captured value."),
        Number("eppAc", p => p.EppAc, (p, v) => p.EppAc = v, "CPU energy preference on AC. 0 favors performance, 100 favors efficiency, and null restores the captured value.", 0, 100),
        Number("eppDc", p => p.EppDc, (p, v) => p.EppDc = v, "CPU energy preference on battery. 0 favors performance, 100 favors efficiency, and null restores the captured value.", 0, 100),
        Number("cpuFreqMaxAc", p => p.CpuFreqMaxAc, (p, v) => p.CpuFreqMaxAc = v, "CPU cap in MHz on AC. 0 uncaps and null restores the captured value."),
        Number("cpuFreqMaxDc", p => p.CpuFreqMaxDc, (p, v) => p.CpuFreqMaxDc = v, "CPU cap in MHz on battery. 0 uncaps and null restores the captured value."),
        Number("gpuMaxClockMHz", p => p.GpuMaxClockMHz, (p, v) => p.GpuMaxClockMHz = v,
            "GPU cap in MHz. The driver range limits nonzero values. 0 uncaps and null leaves clocks alone. Applying requires elevation or the tuning helper."),
        Choice<ModeProfile, FirmwareThermal>("fanMode", p => p.FanMode == FirmwareThermal.Adaptive ? null : p.FanMode, (p, v) => p.FanMode = v,
            "HP firmware thermal mode. Adaptive and null use the firmware default; performance gives the strongest fan. " +
            "cool and quiet are power-limited tables, not extra cooling: under load they hold the GPU near 800 MHz / 8 W (about 1/5 throughput). " +
            "Applying requires compatible HP firmware and elevation or the tuning helper."),
        new("thermalPreset", p => p.ThermalPreset, (p, v) => p.ThermalPreset = ReadThermalPreset(v), new
        {
            type = "object",
            nullable = true,
            required = new[] { "providerId", "presetId" },
            properties = new { providerId = new { type = "string" }, presetId = new { type = "string" } },
            additionalProperties = false,
            description = "Registered firmware thermal preset. Local choices are reported by settings get. Null uses the local provider's default. " +
                "Set either thermalPreset or fanMode in the same patch. Applying requires matching hardware and elevation or the tuning helper.",
        }),
        new("batteryBoost", p => p.BatteryBoost, (p, v) => p.BatteryBoost = v.ValueKind == JsonValueKind.Null ? null : ReadBool("batteryBoost", v),
            new { type = "boolean", nullable = true, description = "NVIDIA Battery Boost. Null leaves it alone. Applying requires the NVIDIA app endpoint." }),
    ];

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            switch (args)
            {
                case [] or ["schema"]:
                    return Reply("schema", "ok", new
                    {
                        commands = new
                        {
                            get = "settings get",
                            set = "settings set [--profile NAME]",
                            apply = "settings apply NAME",
                            @new = "settings new NAME [--from PROFILE]",
                            delete = "settings delete NAME",
                        },
                        setInput = "A nonempty JSON object on stdin. Field names are case-sensitive.",
                        preferences = Preferences.ToDictionary(f => f.Name, f => f.Schema),
                        profile = ProfileFields.ToDictionary(f => f.Name, f => f.Schema),
                    });
                case ["get"]:
                    return Reply("get", "ok", Snapshot());
                case ["set"]:
                case ["set", "--profile", _]:
                    if (!Console.IsInputRedirected) throw new ArgumentException("Pipe a JSON settings object into stdin.");
                    using (var patch = JsonDocument.Parse(await Console.In.ReadToEndAsync()))
                    {
                        string? profile = args.ElementAtOrDefault(2);
                        var config = AppConfig.Update(c => ApplyPatch(c, profile, patch.RootElement));
                        NotifyTray();
                        var mode = profile is null ? null : config.Find(profile);
                        return Reply("set", "saved", mode is null
                            ? new { profile = (string?)null, settings = ReadFields(config, Preferences) }
                            : new { profile = (string?)mode.Name, settings = ReadFields(mode, ProfileFields) });
                    }
                case ["apply", var name]:
                    return await ApplyProfile(name);
                case ["new", var name]:
                    return NewProfile(name, null);
                case ["new", var name, "--from", var from]:
                    return NewProfile(name, from);
                case ["delete", var name]:
                    return DeleteProfile(name);
                default:
                    throw new ArgumentException(
                        "Use settings schema, get, set [--profile NAME], apply NAME, new NAME [--from PROFILE], or delete NAME.");
            }
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            return Reply(args.FirstOrDefault(), "invalidInput", new { error = e.Message }, 2);
        }
        catch (Exception e)
        {
            return Reply(args.FirstOrDefault(), "error", new { error = e.Message }, 1);
        }
    }

    static object Snapshot()
    {
        var config = AppConfig.Load();
        var registry = ThermalPresetRegistry.BuiltIn;
        var thermal = registry.Resolve(null);
        bool elevated = Elevation.IsElevated;
        var liveThermalPreset = elevated && thermal.Provider is { } provider && registry.ReadCurrent() is { } preset
            ? new ThermalPresetSelection(provider.Id, preset.Id) : null;
        int hz = DisplayRefresh.CurrentHz;
        // Sandboxed or virtualized shells can see a stale copy of %APPDATA%: report which file was read and when it was
        // last written, so a caller can compare with the tray app's view.
        var file = new FileInfo(AppConfig.FilePath);
        return new
        {
            configPath = file.FullName,
            configWrittenUtc = file.Exists ? file.LastWriteTimeUtc : (DateTime?)null,
            config.CurrentMode,
            activeProfile = config.Suspended ? null : config.Find(config.CurrentMode)?.Name,
            config.Suspended,
            powerSource = ModeManager.OnAc() ? "ac" : "battery",
            preferences = ReadFields(config, Preferences),
            profiles = config.Modes.Select(p => new { p.Name, p.Description, settings = ReadFields(p, ProfileFields) }),
            capabilities = new
            {
                tuningHelper = TuningHelper.IsInstalled,
                hpFirmwareInterface = HpThermalProfile.IsPresent,
                elevated,
                availableRefreshHz = DisplayRefresh.AvailableHz(),
                thermalPresetProvider = thermal.Provider,
                thermalPresetStatus = thermal.Status,
                thermalPresetDetail = thermal.Message,
            },
            live = new
            {
                overlay = PowerControl.GetOverlay(),
                energySaver = PowerControl.EnergySaverOn,
                refreshHz = hz > 0 ? hz : (int?)null,
                ac = ReadPower(true),
                battery = ReadPower(false),
                fanMode = HpThermalPresets.ToLegacy(liveThermalPreset),
                lastGpuCapRequestApplied = HelperState.Load().GpuCapApplied,
                thermalPreset = liveThermalPreset,
            },
        };
    }

    static object ReadPower(bool ac) => new
    {
        cpuMax = PowerControl.GetCpuMax(ac),
        cpuMaxPCores = PowerControl.GetCpuMaxPCores(ac),
        boost = PowerControl.GetBoost(ac),
        cooling = PowerControl.GetCooling(ac),
        lid = PowerControl.GetLid(ac),
        epp = PowerControl.GetEpp(ac),
        eppPCores = PowerControl.GetEpp(ac, true),
        cpuFreqMax = PowerControl.GetCpuFreqMax(ac),
        cpuFreqMaxPCores = PowerControl.GetCpuFreqMax(ac, true),
    };

    static async Task<int> ApplyProfile(string name)
    {
        var config = AppConfig.Load();
        var profile = Find(config, name);
        List<ProfileApplyStep> steps;
        try { steps = await ModeManager.ApplyWithResultsAsync(config, profile); }
        finally { NotifyTray(); }
        if (config.AutoRefreshRate && System.Diagnostics.Process.GetCurrentProcess().SessionId == 0)
            steps.Add(new("autoRefreshRate", ProfileStepStatus.Skipped, "Display changes require the user's Windows session."));
        bool incomplete = steps.Any(s => s.Status is ProfileStepStatus.Failed or ProfileStepStatus.Skipped);
        bool queued = steps.Any(s => s.Status == ProfileStepStatus.Queued);
        return Reply("apply", incomplete ? "partial" : queued ? "queued" : "applied",
            new { profile = profile.Name, config.AcProfile, config.BatteryProfile, steps }, incomplete ? 3 : 0);
    }

    static int NewProfile(string name, string? from)
    {
        ModeProfile? created = null;
        AppConfig.Update(c => created = c.AddProfile(name, from));
        NotifyTray();
        var profile = created!;
        return Reply("new", "created", new { profile = profile.Name, profile.Description, settings = ReadFields(profile, ProfileFields) });
    }

    static int DeleteProfile(string name)
    {
        ModeProfile? removed = null;
        var config = AppConfig.Update(c => removed = c.RemoveProfile(name));
        NotifyTray();
        return Reply("delete", "deleted", new { profile = removed!.Name, currentProfile = config.CurrentMode, config.AcProfile, config.BatteryProfile });
    }

    internal static void ApplyPatch(AppConfig config, string? profile, JsonElement patch)
    {
        if (profile is null) WriteFields(config, Preferences, patch);
        else
        {
            if (patch.ValueKind == JsonValueKind.Object && patch.TryGetProperty("fanMode", out _) && patch.TryGetProperty("thermalPreset", out _))
                throw new ArgumentException("Set either 'fanMode' or 'thermalPreset' in a profile patch.");
            WriteFields(Find(config, profile), ProfileFields, patch);
        }
    }

    static ThermalPresetSelection? ReadThermalPreset(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 2 ||
            !value.TryGetProperty("providerId", out var provider) || provider.ValueKind != JsonValueKind.String ||
            !value.TryGetProperty("presetId", out var preset) || preset.ValueKind != JsonValueKind.String)
            throw BadValue("thermalPreset", "a JSON object with string providerId and presetId fields, or null");

        var selection = new ThermalPresetSelection(provider.GetString()!, preset.GetString()!);
        return ThermalPresetRegistry.BuiltIn.TryNormalizeRegistered(selection)
            ?? throw new ArgumentException($"Unknown thermal preset '{selection.ProviderId}:{selection.PresetId}'. Run settings get for local choices.");
    }

    static ModeProfile Find(AppConfig config, string name) => config.Find(name)
        ?? throw new ArgumentException($"No profile named '{name}'. Run settings get for available profiles.");

    static Dictionary<string, object?> ReadFields<T>(T target, Field<T>[] fields) =>
        fields.ToDictionary(f => f.Name, f => f.Read(target));

    static void WriteFields<T>(T target, Field<T>[] fields, JsonElement patch)
    {
        if (patch.ValueKind != JsonValueKind.Object) throw new ArgumentException("The settings patch must be a JSON object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in patch.EnumerateObject())
        {
            if (!seen.Add(property.Name)) throw new ArgumentException($"Setting '{property.Name}' is repeated.");
            var field = fields.FirstOrDefault(f => f.Name == property.Name)
                ?? throw new ArgumentException($"Unknown setting '{property.Name}' for this scope. Run settings schema.");
            field.Write(target, property.Value);
        }
        if (seen.Count == 0) throw new ArgumentException("The settings patch is empty.");
    }

    static Field<AppConfig> ProfileName(string name, Func<AppConfig, string> read, Action<AppConfig, string> write) =>
        new(name, c => read(c), (c, v) =>
            write(c, Find(c, v.ValueKind == JsonValueKind.String ? v.GetString()! : throw BadValue(name, "a profile name")).Name),
            new { type = "string", description = "A profile name returned by settings get." });

    static Field<T> Boolean<T>(string name, Func<T, bool> read, Action<T, bool> write, string description) =>
        new(name, t => read(t), (t, v) => write(t, ReadBool(name, v)), new { type = "boolean", description });

    static bool ReadBool(string name, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw BadValue(name, "a JSON boolean"),
    };

    static Field<ModeProfile> Number(string name, Func<ModeProfile, uint?> read, Action<ModeProfile, uint?> write,
        string description, uint min = 0, uint max = uint.MaxValue, bool nullable = true) =>
        new(name, p => read(p), (p, v) =>
        {
            if (nullable && v.ValueKind == JsonValueKind.Null) { write(p, null); return; }
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetUInt32(out uint n) || n < min || n > max)
                throw BadValue(name, $"an integer from {min} to {max}{(nullable ? " or null" : "")}");
            write(p, n);
        }, new { type = "integer", minimum = min, maximum = max, nullable, description });

    static Field<T> Choice<T, TEnum>(string name, Func<T, TEnum?> read, Action<T, TEnum?> write,
        string description, TEnum[]? choices = null, bool nullable = true) where TEnum : struct, Enum
    {
        var values = (choices ?? Enum.GetValues<TEnum>())
            .ToDictionary(v => JsonNamingPolicy.CamelCase.ConvertName(v.ToString()), StringComparer.OrdinalIgnoreCase);
        return new(name, t => read(t), (t, v) =>
        {
            if (nullable && v.ValueKind == JsonValueKind.Null) { write(t, null); return; }
            if (v.ValueKind != JsonValueKind.String || !values.TryGetValue(v.GetString()!, out var choice))
                throw BadValue(name, $"one of {string.Join(", ", values.Keys)}{(nullable ? ", or null" : "")}");
            write(t, choice);
        }, new { type = "string", values = values.Keys.ToArray(), nullable, description });
    }

    static ArgumentException BadValue(string name, string expected) => new($"Setting '{name}' expects {expected}.");

    internal static void NotifyTray()
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(AppConfig.SettingsChangedEvent);
            signal.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { }
        catch (UnauthorizedAccessException) { }
    }

    static int Reply(string? command, string status, object data, int exitCode = 0)
    {
        Console.WriteLine(JsonSerializer.Serialize(new { schemaVersion = SchemaVersion, command, status, data }, Json));
        return exitCode;
    }
}
