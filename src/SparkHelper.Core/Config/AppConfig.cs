using System.Text.Json;
using System.Text.Json.Serialization;
using SparkHelper.Core.Power;

namespace SparkHelper.Core.Config;

/// <summary>A named preset, like G-Helper's Silent / Balanced / Turbo plus custom modes.</summary>
public sealed class ModeProfile
{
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

    public static List<ModeProfile> Defaults() => new()
    {
        new() { Name = "Silent", Overlay = "efficiency", CpuMaxAc = 80, CpuMaxDc = 70, BoostAc = BoostMode.EfficientEnabled, BoostDc = BoostMode.EfficientEnabled },
        new() { Name = "Balanced", Overlay = "balanced", CpuMaxAc = 100, CpuMaxDc = 100 },
        new() { Name = "Turbo", Overlay = "performance", CpuMaxAc = 100, CpuMaxDc = 100, BoostAc = BoostMode.Aggressive, BoostDc = BoostMode.Aggressive },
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
    public DateTime CapturedAt { get; set; }

    public static OriginalSettings Capture() => new()
    {
        Overlay = PowerControl.GetOverlay().ToString().ToLowerInvariant(),
        CpuMaxAc = PowerControl.GetCpuMax(true) ?? 100,
        CpuMaxDc = PowerControl.GetCpuMax(false) ?? 100,
        BoostAc = PowerControl.GetBoost(true) ?? BoostMode.Aggressive,
        BoostDc = PowerControl.GetBoost(false) ?? BoostMode.Aggressive,
        LidAc = PowerControl.GetLid(true) ?? LidAction.Sleep,
        LidDc = PowerControl.GetLid(false) ?? LidAction.Sleep,
        CapturedAt = DateTime.Now,
    };
}

public sealed class AppConfig
{
    public string CurrentMode { get; set; } = "Balanced";
    public List<ModeProfile> Modes { get; set; } = ModeProfile.Defaults();
    public OriginalSettings? Originals { get; set; }
    public int RefreshMs { get; set; } = 1000;
    public bool CsvLogging { get; set; }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SparkHelper");
    public static string FilePath => Path.Combine(Folder, "config.json");
    public static string LogFolder => Path.Combine(Folder, "logs");

    public static AppConfig Load()
    {
        AppConfig cfg;
        try { cfg = File.Exists(FilePath) ? JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), Json) ?? new() : new(); }
        catch { cfg = new(); }
        if (cfg.Modes.Count == 0) cfg.Modes = ModeProfile.Defaults();
        if (cfg.Originals is null) { cfg.Originals = OriginalSettings.Capture(); cfg.Save(); }
        return cfg;
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }

    public ModeProfile? Find(string name) => Modes.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
