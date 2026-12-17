using System.Text.Json;
using System.Text.Json.Serialization;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;

namespace SparkHelper.Core.Config;

/// <summary>A named preset, like G-Helper's Silent / Balanced / Turbo plus custom modes.</summary>
/// <summary>
/// Hover ball content. All: total (system draw on battery, CPU+GPU+NPU on AC) with CPU and GPU watts below.
/// Cycle: one big reading, rotating total → CPU → GPU every few seconds. Total/Cpu/Gpu: that reading only.
/// </summary>
public enum HoverBallView { All, Cycle, Total, Cpu, Gpu }

public sealed record DashboardPosition(int X, int Y);

public sealed class ModeProfile
{
    ThermalPresetSelection? _thermalPreset;
    bool _thermalPresetSpecified;

    /// <summary>Profile settings a newer build wrote that this build does not know; kept so that saving does not drop them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
    public string Name { get; set; } = "";
    /// <summary>efficiency | balanced | performance (the Windows power-mode slider).</summary>
    public string Overlay { get; set; } = "balanced";
    public uint CpuMaxAc { get; set; } = 100;
    public uint CpuMaxDc { get; set; } = 100;
    /// <summary>null = restore the value captured from Windows on first run.</summary>
    public BoostMode? BoostAc { get; set; }
    public BoostMode? BoostDc { get; set; }
    /// <summary>NVIDIA Battery Boost; null = leave alone.</summary>
    public bool? BatteryBoost { get; set; }
    /// <summary>ACPI cooling policy (Active = fan before throttling); null = restore captured value.</summary>
    public CoolingPolicy? CoolingAc { get; set; }
    public CoolingPolicy? CoolingDc { get; set; }
    /// <summary>Energy/performance preference for all cores, 0 (performance) .. 100 (efficiency); null = restore captured.</summary>
    public uint? EppAc { get; set; }
    public uint? EppDc { get; set; }
    /// <summary>CPU frequency cap in MHz for all cores; 0 = no cap; null = restore captured.</summary>
    public uint? CpuFreqMaxAc { get; set; }
    public uint? CpuFreqMaxDc { get; set; }
    /// <summary>GPU clock cap in MHz (admin, applied by the tuning helper); 0 = uncapped; null = leave alone.</summary>
    public uint? GpuMaxClockMHz { get; set; }
    /// <summary>Saved firmware preset scoped to its provider. Null selects the local firmware default.</summary>
    public ThermalPresetSelection? ThermalPreset
    {
        get => _thermalPreset;
        set { _thermalPreset = value; _thermalPresetSpecified = true; }
    }

    /// <summary>Compatibility view for callers using the HP fan mode enum.</summary>
    [JsonIgnore]
    public FirmwareThermal? FanMode
    {
        get => HpThermalPresets.ToLegacy(ThermalPreset);
        set => ThermalPreset = HpThermalPresets.FromLegacy(value);
    }

    // Keep the old field writable by the JSON reader. The new field wins regardless of property order.
    [JsonInclude, JsonPropertyName("FanMode")]
    internal FirmwareThermal? LegacyFanMode
    {
        get => FanMode;
        set
        {
            if (!_thermalPresetSpecified) _thermalPreset = HpThermalPresets.FromLegacy(value);
        }
    }
    /// <summary>One-line description shown in the UI.</summary>
    public string? Description { get; set; }

    public const string DefaultModeName = "Efficient";
    /// <summary>Names of the pre-v4 built-in modes, replaced by the tuned profiles.</summary>
    public static readonly string[] LegacyNames = { "Silent", "Balanced", "Turbo" };

    /// <summary>
    /// Built-in profiles for a laptop: the tuned set on a model its caps were measured on (<see cref="TunedFor"/>),
    /// <see cref="GenericDefaults"/> everywhere else. Used for a new config and for one whose profile list is empty.
    /// </summary>
    public static List<ModeProfile> DefaultsFor(Sustained.PlatformIdentity identity) => TunedFor(identity) ?? GenericDefaults();

    /// <summary>
    /// Profiles with clock caps measured on this exact model, or null. To ship tuned profiles for another model, add a
    /// case here together with the measurements behind the numbers (docs/RESEARCH.md shows the sweep used for this one).
    /// </summary>
    public static List<ModeProfile>? TunedFor(Sustained.PlatformIdentity identity) =>
        HpOmniBookX14.Mismatch(identity) is null ? Defaults() : null;

    /// <summary>
    /// The same three profiles using only settings every Windows laptop has: power mode, energy/performance preference,
    /// boost mode and cooling policy. No CPU or GPU clock caps and no firmware preset, because those numbers are
    /// specific to one chip and one firmware.
    /// </summary>
    public static List<ModeProfile> GenericDefaults() => new()
    {
        new() { Name = "Performance", Description = "Maximum boost, fan first",
                Overlay = "performance", BoostAc = BoostMode.Aggressive, BoostDc = BoostMode.Aggressive,
                CoolingAc = CoolingPolicy.Active, CoolingDc = CoolingPolicy.Active, EppAc = 0, EppDc = 10, CpuFreqMaxAc = 0, CpuFreqMaxDc = 0 },
        new() { Name = DefaultModeName, Description = "Balanced speed, cooler and quieter",
                Overlay = "balanced", BoostAc = BoostMode.EfficientAggressive, BoostDc = BoostMode.EfficientEnabled,
                CoolingAc = CoolingPolicy.Active, CoolingDc = CoolingPolicy.Passive, EppAc = 33, EppDc = 50, CpuFreqMaxAc = 0, CpuFreqMaxDc = 0 },
        new() { Name = "Battery Saver", Description = "Lowest drain, efficiency first",
                Overlay = "efficiency", BoostAc = BoostMode.EfficientEnabled, BoostDc = BoostMode.EfficientEnabled,
                CoolingAc = CoolingPolicy.Passive, CoolingDc = CoolingPolicy.Passive, EppAc = 80, EppDc = 100, CpuFreqMaxAc = 0, CpuFreqMaxDc = 0 },
    };

    /// <summary>
    /// Profiles tuned on the HP OmniBook X 14-ks (RTX Spark N1X). Cap values come from the AC sweep in docs/RESEARCH.md.
    /// Also the reference set for config migrations.
    /// </summary>
    public static List<ModeProfile> Defaults() => new()
    {
        new() { Name = "Performance", Description = "No caps, maximum boost",
                Overlay = "performance", CpuMaxAc = 100, CpuMaxDc = 100, BoostAc = BoostMode.Aggressive, BoostDc = BoostMode.Aggressive,
                CoolingAc = CoolingPolicy.Active, CoolingDc = CoolingPolicy.Active, EppAc = 0, EppDc = 10, CpuFreqMaxAc = 0, CpuFreqMaxDc = 0, GpuMaxClockMHz = 0,
                FanMode = Platform.FirmwareThermal.Performance },
        new() { Name = DefaultModeName, Description = "Near-top speed, cooler and quieter",
                Overlay = "performance", CpuMaxAc = 100, CpuMaxDc = 100, BoostAc = BoostMode.Aggressive, BoostDc = BoostMode.EfficientAggressive,
                CoolingAc = CoolingPolicy.Active, CoolingDc = CoolingPolicy.Active, EppAc = 25, EppDc = 40, CpuFreqMaxAc = 3000, CpuFreqMaxDc = 2600, GpuMaxClockMHz = 1500 },
        new() { Name = "Battery Saver", Description = "Lowest drain, low clocks",
                Overlay = "efficiency", CpuMaxAc = 100, CpuMaxDc = 100, BoostAc = BoostMode.EfficientEnabled, BoostDc = BoostMode.EfficientEnabled,
                CoolingAc = CoolingPolicy.Passive, CoolingDc = CoolingPolicy.Passive, EppAc = 80, EppDc = 100, CpuFreqMaxAc = 2000, CpuFreqMaxDc = 1800, GpuMaxClockMHz = 900 },
    };
}

/// <summary>Windows values captured the first time SparkHelper runs, so "Restore" can undo everything.</summary>
public sealed class OriginalSettings
{
    public string Overlay { get; set; } = "balanced";
    public uint CpuMaxAc { get; set; } = 100;
    public uint CpuMaxDc { get; set; } = 100;
    public BoostMode BoostAc { get; set; } = BoostMode.Aggressive;
    public BoostMode BoostDc { get; set; } = BoostMode.Aggressive;
    public LidAction LidAc { get; set; } = LidAction.Sleep;
    public LidAction LidDc { get; set; } = LidAction.Sleep;

    /// <summary>
    /// The lid action for "Lid: keep on" turned off. A captured "Do nothing" becomes Sleep: the first run on this laptop
    /// (2026-11-21) captured Do nothing because the lid had been set that way by hand, so turning the toggle off, or
    /// exiting, wrote Do nothing back and the lid never slept again.
    /// </summary>
    public static LidAction LidWhenNotKeptOn(LidAction? original) =>
        original is null or LidAction.DoNothing ? LidAction.Sleep : original.Value;
    /// <summary>Windows defaults: Active on AC, Passive on battery.</summary>
    public CoolingPolicy? CoolingAc { get; set; }
    public CoolingPolicy? CoolingDc { get; set; }
    /// <summary>EPP and frequency cap per efficiency class (E = class 0, P = class 1).</summary>
    public uint? EppEAc { get; set; }
    public uint? EppEDc { get; set; }
    public uint? EppPAc { get; set; }
    public uint? EppPDc { get; set; }
    public uint? FreqMaxEAc { get; set; }
    public uint? FreqMaxEDc { get; set; }
    public uint? FreqMaxPAc { get; set; }
    public uint? FreqMaxPDc { get; set; }
    public DateTime CapturedAt { get; set; }

    public void CaptureCppc()
    {
        EppEAc ??= PowerControl.GetEpp(true); EppEDc ??= PowerControl.GetEpp(false);
        EppPAc ??= PowerControl.GetEpp(true, true); EppPDc ??= PowerControl.GetEpp(false, true);
        FreqMaxEAc ??= PowerControl.GetCpuFreqMax(true); FreqMaxEDc ??= PowerControl.GetCpuFreqMax(false);
        FreqMaxPAc ??= PowerControl.GetCpuFreqMax(true, true); FreqMaxPDc ??= PowerControl.GetCpuFreqMax(false, true);
    }

    /// <summary>
    /// True when the captured CPU settings are exactly one of SparkHelper's built-in profiles: they were captured after a
    /// profile had been applied (older versions captured CPPC values late), so they are not the user's originals.
    /// </summary>
    internal bool LooksLikeProfile() => ModeProfile.Defaults().Any(p =>
        p.EppAc == EppPAc && p.EppDc == EppPDc && p.CpuFreqMaxAc == FreqMaxPAc && p.CpuFreqMaxDc == FreqMaxPDc && FreqMaxPAc is > 0);

    /// <summary>Replaces the CPU settings with the active power scheme's Windows defaults (lid and power mode are kept).</summary>
    internal void ResetCpuToWindowsDefaults(Func<string, (uint Ac, uint Dc)?> schemeDefault)
    {
        const string epp = "36687f9e-e3a5-4dbf-b1dc-15eb381c6863", epp1 = "36687f9e-e3a5-4dbf-b1dc-15eb381c6864";
        const string freq = "75b0ae3f-bce0-45a7-8c89-c9611c25e100", freq1 = "75b0ae3f-bce0-45a7-8c89-c9611c25e101";
        const string boost = "be337238-0d82-4146-a960-4f3749d470c7", cooling = "94d3a615-a899-4ac5-ae2b-e4d8f634367f";
        (EppEAc, EppEDc) = schemeDefault(epp) is { } e ? (e.Ac, e.Dc) : ((uint?)null, (uint?)null);
        (EppPAc, EppPDc) = schemeDefault(epp1) is { } e1 ? (e1.Ac, e1.Dc) : (EppEAc, EppEDc);
        (FreqMaxEAc, FreqMaxEDc) = schemeDefault(freq) is { } f ? (f.Ac, f.Dc) : (0u, 0u);
        (FreqMaxPAc, FreqMaxPDc) = schemeDefault(freq1) is { } f1 ? (f1.Ac, f1.Dc) : (FreqMaxEAc, FreqMaxEDc);
        if (schemeDefault(boost) is { } b) { BoostAc = (BoostMode)b.Ac; BoostDc = (BoostMode)b.Dc; }
        if (schemeDefault(cooling) is { } c) { CoolingAc = (CoolingPolicy)c.Ac; CoolingDc = (CoolingPolicy)c.Dc; }
    }

    /// <summary>Windows' default AC/DC index for a processor power setting in the active scheme (registry, read-only).</summary>
    internal static (uint Ac, uint Dc)? SchemeDefault(string setting)
    {
        try
        {
            string key = $@"SYSTEM\CurrentControlSet\Control\Power\PowerSettings\54533251-82be-4824-96c1-47b60b740d00\{setting}\DefaultPowerSchemeValues\{PowerControl.ActiveScheme()}";
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
            return k?.GetValue("ACSettingIndex") is int ac && k.GetValue("DCSettingIndex") is int dc ? ((uint)ac, (uint)dc) : null;
        }
        catch { return null; }
    }

    public static OriginalSettings Capture()
    {
        var o = CaptureBase();
        o.CaptureCppc();
        return o;
    }

    static OriginalSettings CaptureBase() => new()
    {
        Overlay = PowerControl.GetOverlay().ToString().ToLowerInvariant(),
        CpuMaxAc = PowerControl.GetCpuMax(true) ?? 100,
        CpuMaxDc = PowerControl.GetCpuMax(false) ?? 100,
        BoostAc = PowerControl.GetBoost(true) ?? BoostMode.Aggressive,
        BoostDc = PowerControl.GetBoost(false) ?? BoostMode.Aggressive,
        LidAc = PowerControl.GetLid(true) ?? LidAction.Sleep,
        LidDc = PowerControl.GetLid(false) ?? LidAction.Sleep,
        CoolingAc = PowerControl.GetCooling(true) ?? CoolingPolicy.Active,
        CoolingDc = PowerControl.GetCooling(false) ?? CoolingPolicy.Passive,
        CapturedAt = DateTime.Now,
    };
}

public sealed class AppConfig
{
    public string CurrentMode { get; set; } = ModeProfile.DefaultModeName;
    public List<ModeProfile> Modes { get; set; } = ModeProfile.Defaults();
    public OriginalSettings? Originals { get; set; }
    public int RefreshMs { get; set; } = 1000;
    public bool CsvLogging { get; set; }
    /// <summary>Bumped when built-in mode defaults gain new fields, so older config files get migrated.</summary>
    public int ConfigVersion { get; set; }
    public const int CurrentConfigVersion = 10;

    /// <summary>Switch profile automatically when the power source changes (applied by the tuning helper / tray app).</summary>
    public bool AutoSwitch { get; set; } = true;
    /// <summary>Profile used on AC; updated whenever the user picks a profile while plugged in.</summary>
    public string AcProfile { get; set; } = ModeProfile.DefaultModeName;
    /// <summary>Profile used on battery; updated whenever the user picks a profile on battery.</summary>
    public string BatteryProfile { get; set; } = "Battery Saver";

    public string ProfileFor(bool onAc) => onAc ? AcProfile : BatteryProfile;

    /// <summary>Last firmware GPU-memory allocation info seen (persisted so it survives NVIDIA app log resets).</summary>
    public NvApp.GpuAllocationInfo? LastAllocation { get; set; }
    public DateTime? LastAllocationSeen { get; set; }

    /// <summary>
    /// Windows defaults are in effect: SparkHelper was exited from the tray, or "Restore Windows defaults" was used. The
    /// tuning helper then applies device defaults (GPU uncapped, firmware thermal default) and skips auto-switch. Picking a
    /// profile clears it; after an exit (profile still set) the app re-applies the profile on its next start.
    /// </summary>
    public bool Suspended { get; set; }

    /// <summary>"Lid: keep on" quick toggle (re-applied after an exit/restart cycle).</summary>
    public bool LidKeepOn { get; set; }

    /// <summary>The "still running in the notification area" hint was shown (it appears once, on the first close of the window).</summary>
    public bool TrayHintShown { get; set; }
    /// <summary>
    /// Set when this config is created, cleared when the welcome dialog has been shown. Missing means "do not show", so
    /// an older build that rewrites the file cannot bring the dialog back.
    /// </summary>
    public bool ShowWelcome { get; set; }

    /// <summary>
    /// Keep the display on while the GPU is busy: waking the screen under full CUDA load can hang the NVIDIA display driver
    /// (bug check 0x19C). See <see cref="Power.DisplayGuard"/>.
    /// </summary>
    public bool KeepDisplayOnGpuBusy { get; set; } = true;

    /// <summary>
    /// While the GPU is busy on AC, the power button and lid do nothing (AC only), so the laptop does not sleep mid-job:
    /// a power-button standby under CUDA load hung Windows (bug check 0x14F). See <see cref="Power.SleepGuard"/>.
    /// </summary>
    public bool NoSleepOnGpuBusy { get; set; }

    /// <summary>Values the sleep guard replaced; non-null only while it is engaged (or after a crash, until restored).</summary>
    public Power.SleepGuardRestore? SleepGuardRestore { get; set; }

    /// <summary>
    /// GPU first: while the GPU is busy, the CPU's energy preference goes to 100 so the GPU gets more of the shared SoC
    /// power budget. Off by default. See <see cref="Power.GpuFirst"/>.
    /// </summary>
    public bool GpuFirst { get; set; }

    /// <summary>Energy preferences GPU first replaced; non-null only while it is engaged (or after a crash, until restored).</summary>
    public Power.GpuFirstRestore? GpuFirstRestore { get; set; }

    /// <summary>
    /// Background apps kept in Windows Efficiency mode (EcoQoS: efficiency cores, lower clocks), re-applied by the tray app
    /// every 30 s. Process names without ".exe"; a trailing '*' matches a prefix. Empty = off.
    /// </summary>
    public List<string> EfficiencyApps { get; set; } = new();

    /// <summary>
    /// SparkHelper puts itself in Windows Efficiency mode (efficiency cores, low clocks, low memory priority) while
    /// none of its windows is open, and releases memory when the last one closes. Set to false in config.json to keep
    /// it a normal process.
    /// </summary>
    public bool EfficiencyModeForSelf { get; set; } = true;

    /// <summary>HP sustained-performance feature (monitor only by default; see docs/SUSTAINED.md).</summary>
    public Sustained.SustainedSettings Sustained { get; set; } = new();

    /// <summary>
    /// Opt-in for firmware thermal presets on a laptop their provider was not validated on: the approval key of that
    /// provider and model (<see cref="ThermalPresetRegistry.Experimental"/>). Null = off, so nothing is read or written
    /// there. Ignored on a validated laptop.
    /// </summary>
    public string? ExperimentalThermalPresets { get; set; }

    /// <summary>Experimental GPU undervolt (never applied at startup; see docs/UNDERVOLT.md).</summary>
    public Tuning.UndervoltSettings Undervolt { get; set; } = new();

    /// <summary>Hover ball: floating live-stats bubble.</summary>
    public bool HoverBall { get; set; }
    /// <summary>What the hover ball shows: all three readings, a rotation, or one reading.</summary>
    public HoverBallView HoverBallView { get; set; } = HoverBallView.All;
    public int HoverBallX { get; set; } = -1;
    public int HoverBallY { get; set; } = -1;

    /// <summary>Keep the dashboard above other desktop windows.</summary>
    public bool AlwaysOnTop { get; set; }
    /// <summary>Last dashboard position in virtual desktop coordinates.</summary>
    public DashboardPosition? DashboardLocation { get; set; }

    /// <summary>
    /// Auto refresh rate: 60 Hz in Battery Saver, max Hz in other profiles. Off by default — display mode changes are
    /// driver transitions, which is when RTX Spark's display driver stalls.
    /// </summary>
    public bool AutoRefreshRate { get; set; }

    /// <summary>Notify when Windows records a display-driver stall (live kernel dump).</summary>
    public bool StallAlerts { get; set; } = true;

    /// <summary>Global hotkey that cycles profiles, e.g. "Ctrl+Alt+Shift+P". Empty = off.</summary>
    public string CycleHotkey { get; set; } = "Ctrl+Alt+Shift+P";
    /// <summary>Show a short on-screen notice when the profile changes.</summary>
    public bool ShowOsd { get; set; } = true;
    /// <summary>Ask GitHub at start and once a day whether a newer release exists. Nothing is downloaded or installed without a click.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>The newest version a notification was shown for, so each release is announced once.</summary>
    public string? UpdateNotifiedVersion { get; set; }
    /// <summary>
    /// Settings a newer build wrote that this build does not know. The tuning helper is a copy of spark.exe that stays
    /// at the build it was installed from; when it saved the config, settings added since then fell back to their
    /// defaults. Kept here, they are written back unchanged.
    /// </summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SparkHelper");
    public static string FilePath => Path.Combine(Folder, "config.json");
    public static string LogFolder => Path.Combine(Folder, "logs");
    public const string SettingsChangedEvent = @"Local\SparkHelper.SettingsChanged";

    public static AppConfig Load() => Load(locked: false);

    static AppConfig Load(bool locked)
    {
        var read = ReadFile(FilePath);
        bool fresh = read is null;   // no usable config.json: nothing of the user's to keep
        var cfg = read ?? new();
        if (Migrate(cfg, OriginalSettings.Capture, identity: () => Core.Sustained.PlatformIdentity.Current, freshConfig: fresh))
        {
            if (locked) cfg.SaveUnlocked();
            else
            {
                using (ConfigLock.Acquire()) return Load(locked: true);
            }
        }
        return cfg;
    }

    /// <summary>Where the last config file that could not be loaded is kept: one copy, replaced each time.</summary>
    internal static string CorruptCopyPath(string path) => path + ".corrupt";

    /// <summary>
    /// The config in <paramref name="path"/>, or null when there is none or it cannot be loaded. The defaults that
    /// replace an unloadable file are saved over it, so it is copied to <see cref="CorruptCopyPath"/> first: the user's
    /// profiles can still be recovered by hand.
    /// </summary>
    internal static AppConfig? ReadFile(string path)
    {
        if (!File.Exists(path)) return null;
        try { return FromJson(File.ReadAllText(path)); }
        catch (Exception e)
        {
            System.Diagnostics.Debug.WriteLine($"config: {path} could not be loaded ({e.Message}); starting from defaults");
            try { File.Copy(path, CorruptCopyPath(path), overwrite: true); }
            catch (Exception copy) { System.Diagnostics.Debug.WriteLine($"config: no copy of the unloadable file ({copy.Message})"); }
            return null;
        }
    }

    public static AppConfig FromJson(string json) => JsonSerializer.Deserialize<AppConfig>(json, Json) ?? new();
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>
    /// Brings a config of any older version up to <see cref="CurrentConfigVersion"/>. Pure apart from
    /// <paramref name="capture"/> (Windows defaults) and the v3 CPPC capture. Returns true when anything changed.
    /// </summary>
    /// <param name="identity">
    /// This laptop, asked only when built-in profiles are needed (a new config, or an empty profile list). Null (tests of
    /// the version migrations) uses the tuned reference set.
    /// </param>
    /// <param name="freshConfig">True when there was no config.json to load: the profiles are not the user's yet.</param>
    public static bool Migrate(AppConfig cfg, Func<OriginalSettings> capture, Func<string, (uint Ac, uint Dc)?>? schemeDefault = null,
        Func<Sustained.PlatformIdentity>? identity = null, bool freshConfig = false)
    {
        if (cfg.Modes.Count == 0) cfg.Modes = identity is null ? ModeProfile.Defaults() : ModeProfile.DefaultsFor(identity());
        bool dirty = false;
        if (cfg.Originals is null)
        {
            // First run. The tuned caps (CPU 1800–3000 MHz, GPU 900–1500 MHz, HP Performance preset) belong to one
            // laptop. Elsewhere start from the universal profiles and leave auto-switch off, so nothing is applied on
            // unplug before the user has looked at the profiles. A laptop Windows cannot identify counts as elsewhere.
            if (freshConfig && cfg.ConfigVersion == 0 && identity is not null)
            {
                var laptop = identity();
                cfg.Modes = ModeProfile.DefaultsFor(laptop);
                if (ModeProfile.TunedFor(laptop) is null) cfg.AutoSwitch = false;
            }
            if (freshConfig && cfg.ConfigVersion == 0) cfg.ShowWelcome = true;
            cfg.Originals = capture();
            cfg.ConfigVersion = CurrentConfigVersion;
            dirty = true;
        }
        if (cfg.ConfigVersion < 2)
        {
            // v2: cooling policy per mode. Fill it into the built-in modes the user hasn't customised it for.
            foreach (var d in ModeProfile.Defaults())
                if (cfg.Find(d.Name) is { } m && m.CoolingAc is null && m.CoolingDc is null) { m.CoolingAc = d.CoolingAc; m.CoolingDc = d.CoolingDc; }
            // Originals captured before v2 have no cooling values: Windows' defaults are Active (AC) / Passive (battery).
            cfg.Originals.CoolingAc ??= CoolingPolicy.Active;
            cfg.Originals.CoolingDc ??= CoolingPolicy.Passive;
            cfg.ConfigVersion = 2;
            dirty = true;
        }
        if (cfg.ConfigVersion < 3)
        {
            // v3: EPP + CPU frequency cap per mode. Built-in modes get the new defaults if not customised.
            foreach (var d in ModeProfile.Defaults())
                if (cfg.Find(d.Name) is { } m && m.EppAc is null && m.EppDc is null && m.CpuFreqMaxAc is null && m.CpuFreqMaxDc is null)
                { m.EppAc = d.EppAc; m.EppDc = d.EppDc; m.CpuFreqMaxAc = d.CpuFreqMaxAc; m.CpuFreqMaxDc = d.CpuFreqMaxDc; }
            // Originals: these settings were never touched before v3, so the current values are Windows' own.
            cfg.Originals!.CaptureCppc();
            cfg.ConfigVersion = 3;
            dirty = true;
        }
        if (cfg.ConfigVersion < 4)
        {
            // v4: tuned profiles replace Silent / Balanced / Turbo (the sweep showed the tuned ones dominate them).
            // Custom modes are kept after the new built-ins.
            var custom = cfg.Modes.Where(m => !ModeProfile.LegacyNames.Contains(m.Name, StringComparer.OrdinalIgnoreCase)
                                              && ModeProfile.Defaults().All(d => !d.Name.Equals(m.Name, StringComparison.OrdinalIgnoreCase))).ToList();
            cfg.Modes = ModeProfile.Defaults().Concat(custom).ToList();
            cfg.CurrentMode = cfg.CurrentMode.ToLowerInvariant() switch
            {
                "turbo" => "Performance",
                "silent" => "Battery Saver",
                "balanced" => ModeProfile.DefaultModeName,
                _ => cfg.Find(cfg.CurrentMode) is null ? ModeProfile.DefaultModeName : cfg.CurrentMode,
            };
            cfg.ConfigVersion = 4;
            dirty = true;
        }
        if (cfg.ConfigVersion < 5)
        {
            // v5: per-power-source profiles with auto-switch (on by default).
            cfg.AutoSwitch = true;
            cfg.AcProfile = cfg.Find(ModeProfile.DefaultModeName)?.Name ?? cfg.Modes[0].Name;
            cfg.BatteryProfile = cfg.Find("Battery Saver")?.Name ?? cfg.AcProfile;
            cfg.ConfigVersion = 5;
            dirty = true;
        }
        if (cfg.ConfigVersion < 6)
        {
            // v6: shorter built-in descriptions (fit the profile cards). Only replaces text the user did not edit.
            var old = new Dictionary<string, string>
            {
                ["Performance"] = "Highest sustained performance, no caps",
                [ModeProfile.DefaultModeName] = "Near-top performance at much lower power and heat (default)",
                ["Battery Saver"] = "Lowest drain: efficiency mode, low clocks, quiet",
            };
            foreach (var d in ModeProfile.Defaults())
                if (cfg.Find(d.Name) is { } m && (m.Description is null || (old.TryGetValue(d.Name, out var o) && m.Description == o)))
                    m.Description = d.Description;
            cfg.ConfigVersion = 6;
            dirty = true;
        }
        if (cfg.ConfigVersion < 7)
        {
            // v7: firmware fan mode. The built-in Performance profile uses the firmware's Performance fan table.
            if (cfg.Find("Performance") is { ThermalPreset: null } perf) perf.FanMode = FirmwareThermal.Performance;
            cfg.ConfigVersion = 7;
            dirty = true;
        }
        if (cfg.ConfigVersion < 8)
        {
            // v8: CPU "originals" captured after a profile was applied are that profile, not Windows' values; restoring
            // them left the profile's caps in place. Use the power scheme's Windows defaults instead.
            if (cfg.Originals is { } o && o.LooksLikeProfile()) o.ResetCpuToWindowsDefaults(schemeDefault ?? OriginalSettings.SchemeDefault);
            cfg.ConfigVersion = 8;
            dirty = true;
        }
        if (cfg.Sustained is null) { cfg.Sustained = new(); dirty = true; }
        if (cfg.ConfigVersion < 9)
        {
            // v9: sustained-performance trigger hold 20 → 10 s (measured: the decline costs ~1 W per 10 s of waiting).
            if (cfg.Sustained.TriggerHoldSec == 20) cfg.Sustained.TriggerHoldSec = 10;
            cfg.ConfigVersion = 9;
            dirty = true;
        }
        if (cfg.ConfigVersion < 10)
        {
            // v10: the charger pause is off by default. 10 W was the old default, saved in every config; a rate the
            // user chose themself (any other value) stays.
            if (cfg.Sustained.ChargerPauseW == SparkHelper.Core.Sustained.SustainedController.ChargerBusyW) cfg.Sustained.ChargerPauseW = 0;
            cfg.ConfigVersion = 10;
            dirty = true;
        }
        // Profiles referenced by auto-switch must exist (a custom one may have been deleted).
        if (cfg.Find(cfg.AcProfile) is null) { cfg.AcProfile = cfg.Find(ModeProfile.DefaultModeName)?.Name ?? cfg.Modes[0].Name; dirty = true; }
        if (cfg.Find(cfg.BatteryProfile) is null) { cfg.BatteryProfile = cfg.AcProfile; dirty = true; }
        return dirty;
    }

    /// <summary>
    /// Writes this whole object. Prefer <see cref="Update"/> for changes: the tray app, the CLI and the tuning helper all
    /// write this file, and saving an older in-memory copy would undo another process's newer change.
    /// </summary>
    public void Save()
    {
        using (ConfigLock.Acquire()) SaveUnlocked();
    }

    void SaveUnlocked()
    {
        Directory.CreateDirectory(Folder);
        // Write-then-rename so the tray app and the elevated helper never read a half-written file.
        string tmp = FilePath + $".{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, ToJson());
        File.Move(tmp, FilePath, overwrite: true);
    }

    /// <summary>
    /// Read-modify-write under a cross-process lock: loads the current file, applies <paramref name="change"/>, saves and
    /// returns the fresh config. Use the returned object as the new in-memory copy.
    /// </summary>
    public static AppConfig Update(Action<AppConfig> change)
    {
        using (ConfigLock.Acquire())
        {
            var cfg = Load(locked: true);
            change(cfg);
            cfg.SaveUnlocked();
            return cfg;
        }
    }

    /// <summary>A lock file (works across sessions: the helper task runs in session 0, the app in the user's session).</summary>
    internal static class ConfigLock
    {
        [ThreadStatic] static int _depth;   // re-entrant on the same thread (Save inside Update)

        sealed class Held(FileStream? file) : IDisposable
        {
            public void Dispose() { _depth--; file?.Dispose(); }
        }

        public static IDisposable Acquire()
        {
            if (_depth++ > 0) return new Held(null);
            try { return new Held(Open()); }
            catch { _depth--; throw; }
        }

        static FileStream Open()
        {
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, "config.lock");
            var until = DateTime.UtcNow.AddSeconds(5);
            while (true)
            {
                try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
                catch (IOException) when (DateTime.UtcNow < until) { Thread.Sleep(25); }
                catch (UnauthorizedAccessException) when (DateTime.UtcNow < until) { Thread.Sleep(25); }
            }
        }
    }

    public ModeProfile? Find(string name) => Modes.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Longest name accepted for a new profile, so it stays readable in the tray menu and on-screen notices.</summary>
    public const int MaxProfileNameLength = 40;

    /// <summary>Performance, Efficient and Battery Saver can be edited but not deleted.</summary>
    public static bool IsBuiltIn(string name) =>
        ModeProfile.Defaults().Any(d => d.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Adds a custom profile that copies every saved setting of <paramref name="from"/>, or of the current profile when
    /// it is null, under <paramref name="name"/>. Throws <see cref="ArgumentException"/> for a blank, overlong or
    /// duplicate name, or for an unknown source. Returns the new profile.
    /// </summary>
    public ModeProfile AddProfile(string name, string? from = null)
    {
        name = CheckNewProfileName(name);
        var source = from is null
            ? Find(CurrentMode) ?? Find(ModeProfile.DefaultModeName) ?? Modes.FirstOrDefault()
            : Find(from.Trim()) ?? throw new ArgumentException($"No profile named '{from}' to copy. Run settings get for available profiles.");
        if (source is null) throw new ArgumentException("There is no profile to copy.");
        // A serializer round trip copies every saved field, including the thermal preset and fields added later.
        var copy = JsonSerializer.Deserialize<ModeProfile>(JsonSerializer.Serialize(source, Json), Json)!;
        copy.Name = name;
        copy.Description = $"Copy of {source.Name}";
        Modes.Add(copy);
        return copy;
    }

    string CheckNewProfileName(string name)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0) throw new ArgumentException("A profile name can't be blank.");
        if (trimmed.Length > MaxProfileNameLength)
            throw new ArgumentException($"A profile name can be at most {MaxProfileNameLength} characters.");
        if (trimmed.Any(char.IsControl)) throw new ArgumentException("A profile name can't contain control characters.");
        if (trimmed.StartsWith('-')) throw new ArgumentException("A profile name can't start with '-', so it isn't read as an option.");
        if (Find(trimmed) is { } existing) throw new ArgumentException($"A profile named '{existing.Name}' already exists.");
        return trimmed;
    }

    /// <summary>
    /// Removes a custom profile. Built-in profiles, the last profile and the profile in effect are refused (apply another
    /// one first). AC and battery assignments that named it move back to Efficient and Battery Saver, and a remembered
    /// current profile (after an exit or a restore) moves to Efficient. Returns the removed profile.
    /// </summary>
    public ModeProfile RemoveProfile(string name)
    {
        var profile = Find(name.Trim()) ?? throw new ArgumentException($"No profile named '{name}'. Run settings get for available profiles.");
        if (IsBuiltIn(profile.Name)) throw new ArgumentException($"'{profile.Name}' is a built-in profile and can't be deleted.");
        if (Modes.Count == 1) throw new ArgumentException($"'{profile.Name}' is the only profile and can't be deleted.");
        bool current = profile.Name.Equals(CurrentMode, StringComparison.OrdinalIgnoreCase);
        if (current && !Suspended)
            throw new ArgumentException($"'{profile.Name}' is the profile in effect. Apply another profile first.");
        Modes.Remove(profile);
        string fallback = Find(ModeProfile.DefaultModeName)?.Name ?? Modes[0].Name;
        if (current) CurrentMode = fallback;
        if (Find(AcProfile) is null) AcProfile = fallback;
        if (Find(BatteryProfile) is null) BatteryProfile = Find("Battery Saver")?.Name ?? AcProfile;
        return profile;
    }
}
