using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Xml.Linq;

namespace SparkHelper.Core.Fan;

public sealed record AcpiFanReading(DateTimeOffset Time, string Fan, uint Rpm);

/// <summary>Reads fan RPM reported by the Windows ACPI driver during a bounded diagnostic trace.</summary>
public static class AcpiFanTrace
{
    const string Provider = "Microsoft-Windows-Kernel-Acpi";
    const string Query = "*[System[Provider[@Guid='{C514638F-7723-485B-BCFC-96565D735D4A}'] and (EventID=13 or EventID=15)]]";
    // Both the diagnostic-channel and thermal keyword are set on fan rundown and status changes.
    const string ThermalKeywords = "0x8000000000000002";

    public static async Task<IReadOnlyList<AcpiFanReading>> CaptureAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        if (duration < TimeSpan.FromSeconds(1) || duration > TimeSpan.FromMinutes(2))
            throw new ArgumentOutOfRangeException(nameof(duration));
        var session = $"SparkHelper-Fan-{Guid.NewGuid():N}";
        var path = Path.Combine(Path.GetTempPath(), session + ".etl");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Logman("start", session, "-p", Provider, ThermalKeywords, "4", "-o", path,
                "-f", "bincirc", "-max", "16", "-ets");
            try { await Task.Delay(duration, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            finally { await Logman("stop", session, "-ets"); }
            return Read(path);
        }
        finally
        {
            try { File.Delete(path); }
            catch (IOException) { } // Preserve the trace error if the Windows session still holds the file.
        }
    }

    public static IReadOnlyList<AcpiFanReading> Read(string path)
    {
        using var reader = new EventLogReader(new EventLogQuery(Path.GetFullPath(path), PathType.FilePath, Query));
        var readings = new List<AcpiFanReading>();
        while (reader.ReadEvent() is { } item)
        {
            using (item)
            {
                if (Parse(item.ToXml()) is { } reading) readings.Add(reading);
            }
        }
        return readings;
    }

    internal static AcpiFanReading? Parse(string xml)
    {
        XElement root = XElement.Parse(xml);
        XNamespace ns = root.Name.Namespace;
        var system = root.Element(ns + "System");
        string? id = (string?)system?.Element(ns + "EventID");
        var data = root.Element(ns + "EventData");
        string? Value(string name) => data?.Elements(ns + "Data").FirstOrDefault(d => (string?)d.Attribute("Name") == name)?.Value;

        if (id is not ("13" or "15") || (id == "13" && Value("FstSupported") is not ("true" or "1"))) return null;
        string? fan = Value("FanBiosName");
        if (string.IsNullOrWhiteSpace(fan) || !uint.TryParse(Value("Speed"), NumberStyles.None, CultureInfo.InvariantCulture, out uint rpm) || rpm == uint.MaxValue)
            return null;
        string? time = (string?)system?.Element(ns + "TimeCreated")?.Attribute("SystemTime");
        return DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp)
            ? new(timestamp, fan, rpm)
            : null;
    }

    static async Task Logman(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "logman.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start logman.exe.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = (await stdout + Environment.NewLine + await stderr).Trim();
        if (process.ExitCode != 0) throw new InvalidOperationException($"ACPI trace {args[0]} failed for {args[1]} (logman 0x{process.ExitCode:X8}). {output}");
    }
}
