using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using SparkHelper.Core.Memory;

namespace SparkHelper.Core.Sensors;

/// <summary>Reads the published CPU Power tile through Windows UI Automation.</summary>
internal sealed class NvidiaAppCpuPower : IDisposable
{
    public const string Source = "NVIDIA app";
    const int PollMs = 1000;
    static readonly Lazy<(string Label, string Unit)[]> LocalizedLabels = new(ReadLabels);
    static readonly PropertyCondition Groups = new(AutomationElement.ControlTypeProperty, ControlType.Group);

    readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    CancellationTokenSource? _stop;
    readonly Task? _worker;
    volatile Sample? _current;
    sealed record Sample(double? Watts, bool Updating, long At);

    public NvidiaAppCpuPower()
    {
        if (!File.Exists(UnifiedMemory.NvidiaAppPath))
        {
            _ready.SetResult();
            return;
        }

        _stop = new();
        var token = _stop.Token;
        _worker = Task.Run(() => PollAsync(token));
    }

    Sample? Recent => _current is { } sample && Environment.TickCount64 - sample.At <= 3 * PollMs ? sample : null;

    public CpuPowerReading? Reading => Recent is { Updating: true, Watts: double watts }
        ? new(watts, "CPU power") { Source = Source }
        : null;

    public string Status => Recent switch
    {
        { Updating: true } => "NVIDIA app tile updating",
        { Watts: double watts } => $"NVIDIA app tile reads {watts:0.###} W and has not changed recently",
        { Watts: null } => "NVIDIA app Performance tile has no numeric CPU power",
        _ => "open NVIDIA app → System → Performance and leave the window unminimized",
    };

    public async Task WaitAsync(TimeSpan timeout)
    {
        try { await _ready.Task.WaitAsync(timeout).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }

    async Task PollAsync(CancellationToken stop)
    {
        var freshness = new Freshness();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var tile = ReadTile();
                long now = Environment.TickCount64;
                var live = freshness.Observe(tile.Watts, now);
                _current = tile.Found ? new(tile.Watts, live.HasValue, now) : null;
                if (live.HasValue || tile.Watts is null) _ready.TrySetResult();
                await Task.Delay(PollMs, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { _ready.TrySetResult(); }
    }

    internal sealed class Freshness
    {
        double? _previous;
        long? _lastChange;

        public double? Observe(double? watts, long now)
        {
            if (watts is null) _lastChange = null;
            else if (_previous is double previous && previous != watts) _lastChange = now;
            _previous = watts;
            return _lastChange is long changed && now - changed < 12_000 ? watts : null;
        }
    }

    static (bool Found, double? Watts) ReadTile()
    {
        var processes = Process.GetProcessesByName("NVIDIA App");
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    IntPtr window = process.MainWindowHandle;
                    if (window == IntPtr.Zero || IsIconic(window) ||
                        !string.Equals(process.MainModule?.FileName, UnifiedMemory.NvidiaAppPath, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var tile = ReadWindow(window);
                    if (tile.Found) return tile;
                }
                catch (Exception e) when (e is ElementNotAvailableException or COMException or Win32Exception or InvalidOperationException
                    or UnauthorizedAccessException or ArgumentException) { } // Window/provider can disappear during a sample.
            }
            return default;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    internal static (bool Found, double? Watts) ReadWindow(IntPtr window)
    {
        var root = AutomationElement.FromHandle(window);
        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        string[] names;
        using (cache.Activate())
        {
            names = root.FindAll(TreeScope.Descendants, Groups).Cast<AutomationElement>()
                .Where(group => !group.Cached.IsOffscreen).Select(group => group.Cached.Name).ToArray();
        }

        var tile = MatchTile(names, "CPU Power", "Watts");
        if (tile.Found || names.Length == 0) return tile;
        foreach (var (label, unit) in LocalizedLabels.Value)
        {
            tile = MatchTile(names, label, unit);
            if (tile.Found) return tile;
        }
        return default;
    }

    static (bool Found, double? Watts) MatchTile(IEnumerable<string> names, string label, string unit)
    {
        bool found = false;
        foreach (string name in names)
        {
            if (!name.StartsWith(label + " ", StringComparison.OrdinalIgnoreCase)) continue;
            found = true;
            if (ParseTile(name, label, unit) is double watts) return (true, watts);
        }
        return (found, null);
    }

    internal static double? ParseTile(string name, string label, string unit)
    {
        string prefix = label + " ";
        string suffix = " " + unit;
        if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ||
            name.Length <= prefix.Length + suffix.Length) return null;

        string number = name[prefix.Length..^suffix.Length].Trim().Replace(',', '.');
        return double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double watts) && double.IsFinite(watts)
            ? watts : null;
    }

    static (string Label, string Unit)[] ReadLabels()
    {
        string root = Path.GetDirectoryName(Path.GetDirectoryName(UnifiedMemory.NvidiaAppPath))!;
        var directory = Path.Combine(root, "www", "assets", "i18n");
        var labels = new HashSet<(string, string)>();
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
            {
                try
                {
                    using var json = JsonDocument.Parse(File.ReadAllBytes(file));
                    if (json.RootElement.ValueKind == JsonValueKind.Object &&
                        json.RootElement.TryGetProperty("performance", out var perf) && perf.ValueKind == JsonValueKind.Object &&
                        perf.TryGetProperty("cpuPower", out var label) && label.ValueKind == JsonValueKind.String &&
                        perf.TryGetProperty("watt", out var unit) && unit.ValueKind == JsonValueKind.String &&
                        label.GetString()?.Trim() is { Length: > 0 } name && unit.GetString()?.Trim() is { Length: > 0 } suffix)
                        labels.Add((name, suffix));
                }
                catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return labels.ToArray();
    }

    public void Dispose()
    {
        var stop = Interlocked.Exchange(ref _stop, null);
        if (stop is null) return;
        stop.Cancel();
        _ = _worker!.ContinueWith(_ => stop.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsIconic(IntPtr window);
}
