using System.Runtime.InteropServices;
using SparkHelper.Core.Native;

namespace SparkHelper.Core.Sensors;

/// <summary>Thin PDH (performance counter) query wrapper. No admin rights needed.</summary>
public sealed class PdhQuery : IDisposable
{
    IntPtr _query;
    readonly Dictionary<string, IntPtr> _counters = new(StringComparer.OrdinalIgnoreCase);

    public PdhQuery()
    {
        if (PdhApi.PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0)
            throw new InvalidOperationException("PdhOpenQuery failed");
    }

    /// <summary>Add an English counter path. Returns false if the counter does not exist here.</summary>
    public bool Add(string englishPath)
    {
        if (_counters.ContainsKey(englishPath)) return true;
        if (PdhApi.PdhAddEnglishCounterW(_query, englishPath, IntPtr.Zero, out var c) != 0) return false;
        _counters[englishPath] = c;
        return true;
    }

    /// <summary>Add a localized path, e.g. one returned by <see cref="Expand"/>.</summary>
    public bool AddLocalized(string path)
    {
        if (_counters.ContainsKey(path)) return true;
        if (PdhApi.PdhAddCounterW(_query, path, IntPtr.Zero, out var c) != 0) return false;
        _counters[path] = c;
        return true;
    }

    public void Collect() => PdhApi.PdhCollectQueryData(_query);

    public double? Get(string path)
    {
        if (!_counters.TryGetValue(path, out var c)) return null;
        uint st = PdhApi.PdhGetFormattedCounterValue(c, PdhApi.FmtDouble | PdhApi.FmtNoCap100, out _, out var v);
        if (st != 0 || v.CStatus > 1) return null;   // 0 = valid, 1 = new data
        return v.DoubleValue;
    }

    /// <summary>Reads all named instances of a wildcard counter added with <see cref="Add"/>.</summary>
    public IReadOnlyList<(string Name, double? Value)> GetInstances(string path)
    {
        if (!_counters.TryGetValue(path, out var counter)) return [];
        const uint Format = PdhApi.FmtDouble | PdhApi.FmtNoCap100;
        uint size = 0;
        if (PdhApi.PdhGetFormattedCounterArrayW(counter, Format, ref size, out _, IntPtr.Zero) != PdhApi.MoreData || size == 0)
            return [];

        var buffer = Marshal.AllocHGlobal(checked((int)size));
        try
        {
            // PDH can ask for a larger buffer when a device appears between the two calls. Sample it on the next tick.
            if (PdhApi.PdhGetFormattedCounterArrayW(counter, Format, ref size, out uint count, buffer) != 0) return [];
            int stride = Marshal.SizeOf<PdhFmtCounterItem>();
            var values = new List<(string, double?)>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PdhFmtCounterItem>(IntPtr.Add(buffer, i * stride));
                if (Marshal.PtrToStringUni(item.Name) is { } name)
                    values.Add((name, item.Value.CStatus <= 1 ? item.Value.DoubleValue : null));
            }
            return values;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>Expand a wildcard path like <c>\Energy Meter(*)\Power</c> into concrete instance paths.</summary>
    public static List<string> Expand(string wildcard)
    {
        uint len = 0;
        uint st = PdhApi.PdhExpandWildCardPathW(null, wildcard, null, ref len, 0);
        if (st != PdhApi.MoreData || len == 0) return new();
        var buf = new char[len];
        if (PdhApi.PdhExpandWildCardPathW(null, wildcard, buf, ref len, 0) != 0) return new();
        return new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.Contains("(*)")).ToList();
    }

    public static string InstanceOf(string path)
    {
        int a = path.IndexOf('('), b = path.LastIndexOf(')');
        return a >= 0 && b > a ? path.Substring(a + 1, b - a - 1) : path;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) { PdhApi.PdhCloseQuery(_query); _query = IntPtr.Zero; }
    }
}
