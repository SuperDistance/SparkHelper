using System.Runtime.InteropServices;

namespace SparkHelper.App;

internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? className, string windowName);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint processId);

    internal const string GpuProfileArg = "--gpu-profile=";
    internal const string StaleGpuRequest = "The active profile or saved GPU clock cap changed. Try applying it again.";

    internal static bool IsCurrentGpuRequest(string expectedProfile, uint cap)
    {
        var cfg = Core.Config.AppConfig.Load();
        return string.Equals(expectedProfile, cfg.CurrentMode, StringComparison.OrdinalIgnoreCase) &&
            (cfg.Find(cfg.CurrentMode) is not { } profile || (!cfg.Suspended && profile.GpuMaxClockMHz == cap));
    }

    [STAThread]
    static void Main(string[] args)
    {
        int eb = Array.IndexOf(args, "--export-brand");
        if (eb >= 0) { Branding.ExportAll(eb + 1 < args.Length ? args[eb + 1] : "brand"); return; }

        // Elevated helper mode (launched through UAC by the UI):
        //   SparkHelper.exe --gpu-lock <min> <max> --result <file>   |   SparkHelper.exe --gpu-reset --result <file>
        int gl = Array.IndexOf(args, "--gpu-lock"), gr = Array.IndexOf(args, "--gpu-reset");
        if (gl >= 0 || gr >= 0)
        {
            int ri = Array.IndexOf(args, "--result");
            string output;
            try
            {
                uint cap = gr >= 0 ? 0 : uint.Parse(args[gl + 2]);
                string? profile = args.FirstOrDefault(arg => arg.StartsWith(GpuProfileArg, StringComparison.Ordinal));
                // The active profile or its cap may have changed while the UAC prompt was open.
                if (profile is not null && !IsCurrentGpuRequest(profile[GpuProfileArg.Length..], cap)) output = StaleGpuRequest;
                else if (gr >= 0)
                    output = $"GPU clock reset · {Core.Tuning.GpuTuning.Describe(Core.Tuning.GpuTuning.ResetClocks())}";
                else
                    output = $"GPU graphics clock cap request ({cap} MHz) · {Core.Tuning.GpuTuning.Describe(Core.Tuning.GpuTuning.LockClocks(uint.Parse(args[gl + 1]), cap))}";
            }
            catch (Exception e) { output = $"error: {e.Message}"; }
            if (ri >= 0 && ri + 1 < args.Length) File.WriteAllText(args[ri + 1], output);
            return;
        }

        // Keep the signals alive from before mutex acquisition so a launch during startup can be delivered later.
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, MainForm.ShowEvent);
        using var exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, MainForm.ExitEvent);
        using var settingsSignal = new EventWaitHandle(false, EventResetMode.AutoReset, MainForm.SettingsEvent);
        using var sustainedSignal = new EventWaitHandle(false, EventResetMode.AutoReset, MainForm.SustainedEvent);
        using var memorySignal = new EventWaitHandle(false, EventResetMode.AutoReset, MainForm.MemoryEvent);
        using var mutex = new Mutex(true, @"Local\SparkHelper.SingleInstance", out bool first);
        bool exit = args.Contains("--exit");
        if (!first)
        {
            // Already running: "--exit" asks it to quit cleanly (installers/updaters), otherwise bring its window up.
            if (!exit && args.Contains("--tray")) return;
            if (!exit)
            {
                // A launcher with foreground rights can pass them to the running dashboard before signalling it.
                var hwnd = FindWindow(null, MainForm.WindowTitle);
                if (hwnd != IntPtr.Zero && GetWindowThreadProcessId(hwnd, out uint pid) != 0) AllowSetForegroundWindow(pid);
            }
            // "--settings", "--sustained" and "--memory" open that window in the running app (for shortcuts).
            (exit ? exitSignal : args.Contains("--settings") ? settingsSignal : args.Contains("--sustained") ? sustainedSignal
                : args.Contains("--memory") ? memorySignal : showSignal).Set();
            return;
        }
        if (exit) return;
        ApplicationConfiguration.Initialize();
        // The whole UI is dark: title bars, scroll bars, drop-downs, menus and dialogs follow instead of staying light.
        // After Initialize (setting the mode first can create a window, which Initialize then refuses), and never
        // fatal: it is appearance only.
#pragma warning disable WFO5001
        try { Application.SetColorMode(SystemColorMode.Dark); }
        catch (Exception e) { System.Diagnostics.Debug.WriteLine($"dark mode: {e.Message}"); }
#pragma warning restore WFO5001
        Application.AddMessageFilter(new Theme.FocusCueFilter());
        Application.Run(new MainForm(startHidden: args.Contains("--tray")));
    }
}
