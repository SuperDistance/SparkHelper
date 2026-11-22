using System.Diagnostics.Eventing.Reader;
using System.Text.RegularExpressions;

namespace SparkHelper.Core.Diagnostics;

public sealed record LiveDumpBurst(DateTime Start, int Events, IReadOnlyList<string> Codes, IReadOnlyList<string> Preceding);

/// <summary>
/// Summarises "halts": Windows writes live kernel dumps (WER LiveKernelEvent) when the display stack stalls without a
/// blue screen. On the N1X these come as triplets 0x1A8 (VIDEO_DXGKRNL_BLACK_SCREEN_LIVEDUMP), 0x1B8
/// (VIDEO_MINIPORT_BLACK_SCREEN_LIVEDUMP) and 0x31C8, typically right after Modern Standby exit, AC/battery changes
/// (often a flapping USB-C charger) or heavy GPU work — i.e. driver/platform behaviour, independent of SparkHelper.
/// This report lists bursts with what happened just before, for bug reports to the driver vendor.
/// </summary>
public static class EventReport
{
    static readonly Dictionary<string, string> CodeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1a8"] = "dxgkrnl black screen", ["1b8"] = "display miniport black screen", ["31c8"] = "power-button / watchdog live dump",
        ["141"] = "GPU engine timeout", ["117"] = "GPU TDR timeout", ["193"] = "dxgkrnl live dump", ["15f"] = "connected-standby watchdog",
    };

    public static string Describe(string code) => CodeNames.TryGetValue(code, out var n) ? $"0x{code} {n}" : $"0x{code}";

    public static List<LiveDumpBurst> Bursts(TimeSpan window)
    {
        var since = DateTime.Now - window;
        var dumps = new List<(DateTime T, string Code)>();
        foreach (var e in Query("Application", $"*[System[(EventID=1001) and TimeCreated[timediff(@SystemTime) <= {(long)window.TotalMilliseconds}]]]"))
        {
            using (e)
            {
                string msg = SafeMessage(e);
                if (!msg.Contains("LiveKernelEvent")) continue;
                var m = Regex.Match(msg, @"P1:\s*(\S+)");
                dumps.Add((e.TimeCreated ?? since, m.Success ? m.Groups[1].Value : "?"));
            }
        }
        var power = new List<(DateTime T, string What)>();
        foreach (var e in Query("System", $"*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=105 or EventID=506 or EventID=507 or EventID=41) and TimeCreated[timediff(@SystemTime) <= {(long)(window.TotalMilliseconds + 600_000)}]]]"))
        {
            using (e)
            {
                string what = e.Id switch
                {
                    105 => e.Properties.Count > 0 && e.Properties[0].Value is bool ac ? (ac ? "AC connected" : "AC disconnected") : "power source change",
                    506 => "standby enter", 507 => "standby exit", 41 => "unclean reboot", _ => $"kernel-power {e.Id}",
                };
                power.Add((e.TimeCreated ?? since, what));
            }
        }
        dumps.Sort((a, b) => a.T.CompareTo(b.T));
        var bursts = new List<LiveDumpBurst>();
        int i = 0;
        while (i < dumps.Count)
        {
            var start = dumps[i].T;
            int j = i;
            while (j + 1 < dumps.Count && (dumps[j + 1].T - dumps[j].T).TotalSeconds <= 90) j++;
            var codes = dumps.Skip(i).Take(j - i + 1).Select(d => d.Code).Distinct().ToList();
            var before = power.Where(p => p.T >= start.AddMinutes(-3) && p.T <= start.AddSeconds(30)).OrderBy(p => p.T)
                              .Select(p => $"{p.T:HH:mm:ss} {p.What}").ToList();
            bursts.Add(new LiveDumpBurst(start, j - i + 1, codes, before));
            i = j + 1;
        }
        return bursts;
    }

    /// <summary>Number of AC/battery changes within <paramref name="window"/>; many in a short time = flapping charger.</summary>
    public static int PowerSourceChanges(TimeSpan window) =>
        Query("System", $"*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=105 and TimeCreated[timediff(@SystemTime) <= {(long)window.TotalMilliseconds}]]]")
            .Select(e => { e.Dispose(); return 1; }).Sum();

    /// <summary>Time of the most recent Modern Standby exit (Kernel-Power 507), if any.</summary>
    public static DateTime? LastStandbyExit()
    {
        foreach (var e in Query("System", "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=507]]", newestFirst: true))
            using (e) return e.TimeCreated;
        return null;
    }

    static IEnumerable<EventRecord> Query(string log, string xpath, bool newestFirst = false)
    {
        EventLogReader reader;
        try { reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = newestFirst }); }
        catch { yield break; }
        using (reader)
        {
            while (true)
            {
                EventRecord? r;
                try { r = reader.ReadEvent(); } catch { yield break; }
                if (r is null) yield break;
                yield return r;
            }
        }
    }

    static string SafeMessage(EventRecord e) { try { return e.FormatDescription() ?? ""; } catch { return ""; } }
}
