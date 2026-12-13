using System.Diagnostics;
using SparkHelper.Core.Diagnostics;

namespace SparkHelper.App;

/// <summary>
/// Runs the load test for the app: `spark.exe load` as a child process, so the load's threads and its Direct3D device
/// stay out of the tray app and stopping it is one kill. The child ends by itself after its time, when this app
/// exits (it watches our process id), or on <see cref="Stop"/>. It keeps running when the Sustained window closes.
/// </summary>
internal static class LoadTestRunner
{
    static readonly object Gate = new();
    static Process? _process;
    static LoadKind _kind;
    static DateTime _ends;
    static string? _result, _error;
    static bool _stopped;

    static LoadTestRunner() => Application.ApplicationExit += (_, _) => Stop();

    static string SparkExe => Path.Combine(AppContext.BaseDirectory, "spark.exe");

    public static bool Running { get { lock (Gate) return _process is { HasExited: false }; } }

    /// <summary>The kind of the load in progress and the time it has left.</summary>
    public static (LoadKind Kind, TimeSpan Left)? Current
    {
        get { lock (Gate) return _process is { HasExited: false } ? (_kind, _ends > DateTime.Now ? _ends - DateTime.Now : TimeSpan.Zero) : null; }
    }

    /// <summary>What the last run reported: its averages, why it failed, or that it was stopped. Null before any run.</summary>
    public static string? LastOutcome
    {
        get
        {
            lock (Gate)
            {
                if (_process is null || !_process.HasExited) return null;
                if (_error is not null) return $"Load test failed: {_error}";
                if (_result is not null) return (_stopped ? "Stopped. " : "Finished. ") + _result;
                return _stopped ? "Load test stopped." : "Load test ended without a result.";
            }
        }
    }

    /// <summary>Starts a load. Returns the reason when it cannot start, else null.</summary>
    public static string? Start(LoadKind kind, int seconds)
    {
        lock (Gate)
        {
            if (_process is { HasExited: false }) return "A load test is already running.";
            if (!File.Exists(SparkExe)) return "The load test needs spark.exe next to SparkHelper.exe.";
            seconds = LoadTest.ClampSeconds(seconds);
            var info = new ProcessStartInfo(SparkExe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            foreach (string arg in new[] { "load", LoadTest.Word(kind), "--seconds", seconds.ToString(), "--parent", Environment.ProcessId.ToString() })
                info.ArgumentList.Add(arg);
            Process process;
            try { process = Process.Start(info) ?? throw new InvalidOperationException("the process did not start"); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return $"Could not start the load test: {ex.Message}";
            }
            _process?.Dispose();
            _process = process; _kind = kind; _ends = DateTime.Now.AddSeconds(seconds);
            _result = _error = null; _stopped = false;
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is string line && line.StartsWith("Result: ", StringComparison.Ordinal)) lock (Gate) _result = line["Result: ".Length..];
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is string line && line.StartsWith("error: ", StringComparison.Ordinal)) lock (Gate) _error = line["error: ".Length..];
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            // The load must not make this app's own windows sluggish: it runs at full tilt anyway on an idle machine.
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return null;
        }
    }

    /// <summary>Ends the load early. The child is asked first, so that it still reports its averages; then it is killed.</summary>
    public static void Stop()
    {
        Process process;
        lock (Gate)
        {
            if (_process is not { HasExited: false } running) return;
            process = running;
            _stopped = true;
        }
        try
        {
            try { process.StandardInput.WriteLine("stop"); process.StandardInput.Flush(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
            if (!process.WaitForExit(2500)) { process.Kill(entireProcessTree: true); process.WaitForExit(2000); }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
