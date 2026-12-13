using System.Globalization;
using System.Text.Json;
using SparkHelper.Core.Config;

namespace SparkHelper.Core.Sustained;

/// <summary>
/// Writes the controller's telemetry (CSV, one row per sample) and events (JSON lines) to
/// %APPDATA%\SparkHelper\sustained\. Empty CSV fields mean "unavailable", never zero.
/// </summary>
public sealed class SustainedRecorder : IDisposable
{
    public static string Folder => Path.Combine(AppConfig.Folder, "sustained");
    public const string CsvHeader = "time,ac,gpu_w,gpu_mhz,gpu_util,gpu_c,pstate,reasons,cpu_w,npu_w,measured_soc_w,soc_c,pl1_w,pl2_w,fan_rpm,class,state,battery_c,gpu_mv,sustained_provider,charge_w,discharge_w,battery_mwh";

    readonly StreamWriter _csv;
    readonly StreamWriter _events;
    public string CsvPath { get; }
    public string EventsPath { get; }

    public SustainedRecorder(string? folder = null, string? stem = null)
    {
        folder ??= Folder;
        Directory.CreateDirectory(folder);
        stem ??= DateTime.Now.ToString("yyyyMMdd-HHmmss");
        CsvPath = Path.Combine(folder, $"telemetry-{stem}.csv");
        // A file written by an older version has an older header: appending new columns under it would drop them in
        // every CSV reader. Start a new file instead (telemetry-<stem>-2.csv, -3, ...).
        for (int n = 2; File.Exists(CsvPath) && FirstLine(CsvPath) is string h && h != CsvHeader; n++)
            CsvPath = Path.Combine(folder, $"telemetry-{stem}-{n}.csv");
        EventsPath = Path.Combine(folder, $"events-{stem}.jsonl");
        _csv = new StreamWriter(new FileStream(CsvPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        _events = new StreamWriter(new FileStream(EventsPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        if (_csv.BaseStream.Length == 0) _csv.WriteLine(CsvHeader);
    }

    /// <summary>
    /// Deletes this recorder's own files (telemetry-*.csv, events-*.jsonl) last written more than <paramref name="keepDays"/>
    /// days ago. Returns how many were removed; 0 days keeps everything. Other files in the folder are never touched.
    /// </summary>
    public static int Prune(string folder, int keepDays, DateTime now)
    {
        if (keepDays <= 0 || !Directory.Exists(folder)) return 0;
        int removed = 0;
        foreach (string pattern in new[] { "telemetry-*.csv", "events-*.jsonl" })
            foreach (string file in Directory.EnumerateFiles(folder, pattern))
            {
                try
                {
                    if (now - File.GetLastWriteTime(file) <= TimeSpan.FromDays(keepDays)) continue;
                    File.Delete(file);
                    removed++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* In use or protected: try again tomorrow. */ }
            }
        return removed;
    }

    static string? FirstLine(string path)
    {
        try
        {
            using var r = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return r.ReadLine();
        }
        catch (IOException) { return null; }
    }

    public void Write(SustainedSample s, Bottleneck? kind = null, ControllerState? state = null) => _csv.WriteLine(Row(s, kind, state));

    public static string Row(SustainedSample s, Bottleneck? kind = null, ControllerState? state = null)
    {
        static string F(double? v, string fmt = "0.###") => v is double d ? d.ToString(fmt, CultureInfo.InvariantCulture) : "";
        static string U(ulong? v) => v is ulong u ? u.ToString(CultureInfo.InvariantCulture) : "";
        return string.Join(",",
            s.Time.ToString("o", CultureInfo.InvariantCulture), s.OnAc is bool a ? (a ? "1" : "0") : "",
            F(s.GpuW), U(s.GpuMhz), U(s.GpuUtil), U(s.GpuTempC), s.PState?.ToString(CultureInfo.InvariantCulture) ?? "",
            s.Reasons is ulong r ? $"0x{r:X}" : "", F(s.CpuW), F(s.NpuW), F(s.MeasuredSocW), F(s.SocTempC, "0.0"),
            F(s.Pl1W), F(s.Pl2W), F(s.FanRpm), kind?.ToString() ?? "", state?.ToString() ?? "", F(s.BatteryTempC, "0"), F(s.GpuCoreMv, "0"), s.ProviderId ?? "", F(s.BatteryChargeW, "0.0"), F(s.BatteryDischargeW, "0.0"), F(s.BatteryMwh, "0"));
    }

    public void Write(ControllerEvent e) =>
        _events.WriteLine(JsonSerializer.Serialize(new { time = e.Time.ToString("o", CultureInfo.InvariantCulture), kind = e.Kind, message = e.Message }));

    public void Dispose() { _csv.Dispose(); _events.Dispose(); }
}
