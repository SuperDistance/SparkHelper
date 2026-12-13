using System.Text.Json;

namespace SparkHelper.Core.Config;

public sealed record GpuCapState(uint Mhz, DateTime At);

/// <summary>Battery pack temperature read by the elevated helper (HP WMI 0x07); null TempC = read failed.</summary>
public sealed record BatteryTempState(DateTime At, double? TempC);

/// <summary>The most recent helper run that changed nothing and was therefore kept out of tuning-helper.log.</summary>
public sealed record QuietRunState(DateTime At, string Result);

/// <summary>
/// State written only by the tuning helper (and `spark gpu-clock --reset`), kept out of config.json so the tray app saving
/// its settings can never overwrite it with an older copy.
/// </summary>
public sealed class HelperState
{
    /// <summary>Last GPU clock cap the helper applied (0 = uncapped) and when; lets it skip redundant driver calls.</summary>
    public GpuCapState? GpuCapApplied { get; set; }

    /// <summary>Last HP thermal-profile re-send the elevated side attempted (rate limit; failed writes count too).</summary>
    public Sustained.ReassertResult? LastReassert { get; set; }

    /// <summary>Answer to the most recent re-send request (written, refused or failed), matched by request id.</summary>
    public Sustained.ReassertResult? LastReassertResult { get; set; }

    /// <summary>Last battery temperature reading (taken on every helper run).</summary>
    public BatteryTempState? Battery { get; set; }

    /// <summary>Last run that found everything already applied (logged at most hourly; see TuningHelper.LogUnchanged).</summary>
    public QuietRunState? LastQuietRun { get; set; }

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

    /// <summary>Read-modify-write under the config lock, so the GPU cap and re-send records never erase each other.</summary>
    public static void Update(Action<HelperState> change)
    {
        try
        {
            using (AppConfig.ConfigLock.Acquire())
            {
                var s = Load();
                change(s);
                s.Save();
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void Set(GpuCapState? applied) => Update(s => s.GpuCapApplied = applied);
}
