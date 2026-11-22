using System.Text.Json;

namespace SparkHelper.Core.Config;

public sealed record GpuCapState(uint Mhz, DateTime At);

/// <summary>
/// State written only by the tuning helper (and `spark gpu-clock --reset`), kept out of config.json so the tray app saving
/// its settings can never overwrite it with an older copy.
/// </summary>
public sealed class HelperState
{
    /// <summary>Last GPU clock cap the helper applied (0 = uncapped) and when; lets it skip redundant driver calls.</summary>
    public GpuCapState? GpuCapApplied { get; set; }

    public static string FilePath => Path.Combine(AppConfig.Folder, "helper-state.json");

    public static HelperState Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<HelperState>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(AppConfig.Folder);
        string tmp = FilePath + $".{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public static void Set(GpuCapState? applied)
    {
        try { new HelperState { GpuCapApplied = applied }.Save(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
