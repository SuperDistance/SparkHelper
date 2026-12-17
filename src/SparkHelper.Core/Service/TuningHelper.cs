using System.Diagnostics;
using System.Security.Principal;
using SparkHelper.Core.Config;
using SparkHelper.Core.Power;
using SparkHelper.Core.Tuning;

namespace SparkHelper.Core.Service;

/// <summary>
/// Applies admin-only tuning (the GPU clock cap and firmware thermal preset) without a UAC prompt each time:
/// a one-time elevated install copies the self-contained CLI to Program Files (admin-only, so the elevated
/// binary cannot be swapped by a normal process) and registers a scheduled task that runs it with highest
/// privileges at logon and on resume. Profile switches trigger the same task on demand. The task validates
/// the GPU cap against the driver and the firmware thermal preset against the local provider.
/// </summary>
public static class TuningHelper
{
    public const string TaskPath = @"\SparkHelper\";
    public const string TaskName = "ApplyTuning";
    public static string FullTaskName => TaskPath + TaskName;
    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SparkHelper");
    public static string HelperExe => Path.Combine(InstallDir, "spark.exe");

    public static bool IsInstalled => File.Exists(HelperExe) && Schtasks("/query", "/tn", FullTaskName).Code == 0;

    /// <summary>Product version of the installed helper copy ("0.3.0-preview.2+c1c218c…"), or null when there is none.</summary>
    public static string? InstalledVersion => ProductVersion(HelperExe);

    /// <summary>
    /// The helper is a copy of spark.exe made by Install. True when that copy is a different build from the spark.exe
    /// that ships with this program, so installing again would update it. False when either file is missing.
    /// </summary>
    public static bool UpdateAvailable(string? bundledSpark = null) =>
        ProductVersion(HelperExe) is string installed
        && ProductVersion(bundledSpark ?? Path.Combine(AppContext.BaseDirectory, "spark.exe")) is string bundled
        && !string.Equals(installed, bundled, StringComparison.Ordinal);

    /// <summary>
    /// What the helper did in a run started after <paramref name="since"/>: its log lines (without timestamps), or the
    /// "nothing to change" record when the run was not logged. Null when no run finished within the timeout. A run
    /// waits 8 s for the power source to settle (45 s more on battery) before it does anything.
    /// </summary>
    public static async Task<string?> WaitForRunAsync(DateTime since, TimeSpan timeout, CancellationToken cancel = default)
    {
        var deadline = DateTime.Now + timeout;
        while (DateTime.Now < deadline && !cancel.IsCancellationRequested)
        {
            try { await Task.Delay(1000, cancel); } catch (OperationCanceledException) { return null; }
            if (RunResult(since) is string result) return result;
        }
        return null;
    }

    /// <summary>Lines the helper logged after <paramref name="since"/> (once it has stopped writing), or its latest quiet run.</summary>
    internal static string? RunResult(DateTime since, string? logPath = null, QuietRunState? quiet = null, bool readState = true)
    {
        try
        {
            string path = logPath ?? LogPath;
            if (File.Exists(path) && File.GetLastWriteTime(path) > since && DateTime.Now - File.GetLastWriteTime(path) > TimeSpan.FromMilliseconds(700))
            {
                var lines = File.ReadLines(path).TakeLast(8)
                    .Select(line => (At: Stamp(line), Text: line))
                    .Where(line => line.At > since)
                    .Select(line => line.Text[(line.Text.IndexOf(' ') + 1)..].Trim())
                    .ToList();
                if (lines.Count > 0) return string.Join(" · ", lines).Replace(" | ", " · ");
            }
            quiet ??= readState ? HelperState.Load().LastQuietRun : null;
            return quiet is { } q && q.At > since ? q.Result.Replace(" | ", " · ") : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }

        static DateTime Stamp(string line)
        {
            int space = line.IndexOf(' ');
            return space > 0 && DateTime.TryParse(line[..space], System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeLocal, out var at) ? at : DateTime.MinValue;
        }
    }

    static string? ProductVersion(string path)
    {
        try { return File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).ProductVersion : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>True when <paramref name="exe"/> is a self-contained single-file build (no loose dlls / no .NET install needed).</summary>
    public static bool IsSingleFile(string exe) => !File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "SparkHelper.Core.dll"));

    /// <summary>Must run elevated. Returns a human-readable result.</summary>
    public static string Install(string sourceExe)
    {
        if (!Elevation.IsElevated) return "install needs administrator rights";
        if (!IsSingleFile(sourceExe)) return "install from the published single-file spark.exe (dotnet publish), not a debug build";
        Directory.CreateDirectory(InstallDir);
        StopRunningHelper();
        if (!string.Equals(Path.GetFullPath(sourceExe), Path.GetFullPath(HelperExe), StringComparison.OrdinalIgnoreCase))
            File.Copy(sourceExe, HelperExe, overwrite: true);

        string sid = WindowsIdentity.GetCurrent().User!.Value;
        // S4U ("run whether the user is logged on or not", no stored password): the task runs as this user with their
        // profile and config, but in the non-interactive session. spark.exe is a console program, and with an
        // interactive token every profile switch flashed a console/Terminal window for the length of the run.
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>SparkHelper: apply the profile for the current power source and its GPU clock cap (logon, resume, AC/battery change, on demand).</Description></RegistrationInfo>
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{sid}</UserId><Delay>PT20S</Delay></LogonTrigger>
                <EventTrigger><Enabled>true</Enabled><Delay>PT10S</Delay>
                  <Subscription>&lt;QueryList&gt;&lt;Query Id="0" Path="System"&gt;&lt;Select Path="System"&gt;*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1]]&lt;/Select&gt;&lt;/Query&gt;&lt;/QueryList&gt;</Subscription>
                </EventTrigger>
                <EventTrigger><Enabled>true</Enabled><Delay>PT2S</Delay>
                  <Subscription>&lt;QueryList&gt;&lt;Query Id="0" Path="System"&gt;&lt;Select Path="System"&gt;*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=105]]&lt;/Select&gt;&lt;/Query&gt;&lt;/QueryList&gt;</Subscription>
                </EventTrigger>
              </Triggers>
              <Principals><Principal id="Author"><UserId>{sid}</UserId><LogonType>S4U</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>Queue</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT5M</ExecutionTimeLimit><Hidden>true</Hidden><StartWhenAvailable>true</StartWhenAvailable>
              </Settings>
              <Actions Context="Author"><Exec><Command>"{HelperExe}"</Command><Arguments>apply-tuning</Arguments></Exec></Actions>
            </Task>
            """;
        string tmp = Path.Combine(Path.GetTempPath(), $"sparkhelper-task-{Guid.NewGuid():N}.xml");
        File.WriteAllText(tmp, xml, System.Text.Encoding.Unicode);
        try
        {
            var r = Schtasks("/create", "/tn", FullTaskName, "/xml", tmp, "/f");
            return r.Code == 0 ? $"Installed {HelperExe} and task {FullTaskName} (logon, resume, AC/battery change)." : $"task creation failed: {r.Output}";
        }
        finally { File.Delete(tmp); }
    }

    /// <summary>Ends a running task instance and any helper process so the binary can be replaced or removed.</summary>
    static void StopRunningHelper()
    {
        Schtasks("/end", "/tn", FullTaskName);
        foreach (var p in Process.GetProcessesByName("spark"))
        {
            try
            {
                if (p.Id != Environment.ProcessId && string.Equals(p.MainModule?.FileName, HelperExe, StringComparison.OrdinalIgnoreCase))
                { p.Kill(); p.WaitForExit(5000); }
            }
            catch { }
            finally { p.Dispose(); }
        }
    }

    public static string Uninstall()
    {
        if (!Elevation.IsElevated) return "uninstall needs administrator rights";
        StopRunningHelper();
        var r = Schtasks("/delete", "/tn", FullTaskName, "/f", "/hresult");
        const int taskNotFound = unchecked((int)0x80070002);
        if (r.Code != 0 && r.Code != taskNotFound) return $"Could not remove scheduled task {FullTaskName}: {r.Output}";
        string thermal = ModeManager.ApplyThermalPreset(selection: null) is { } step ? " " + step.Message : "";
        try { RemoveHelperFiles(InstallDir); } catch (Exception e) { return $"Task removed. Could not remove helper files: {e.Message}.{thermal}"; }
        return "Uninstalled helper and task." + thermal;
    }

    internal static void RemoveHelperFiles(string directory)
    {
        // A portable installation can share this directory and uses spark.exe as its CLI.
        if (!Directory.Exists(directory) || File.Exists(Path.Combine(directory, "SparkHelper.exe"))) return;
        File.Delete(Path.Combine(directory, "spark.exe"));
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }

    /// <summary>Asks the installed task to apply the current profile now (no UAC). Returns false if not installed.</summary>
    public static bool TriggerApply() => IsInstalled && Schtasks("/run", "/tn", FullTaskName).Code == 0;

    /// <summary>
    /// Executed by the task (elevated) at logon, resume, power-source change and on demand.
    /// With auto-switch on and the current profile not matching the power source, the whole profile for that source
    /// is applied. Otherwise, the current profile's GPU cap and firmware thermal preset are re-applied.
    /// </summary>
    public static string ApplyFromConfig()
    {
        if (!Elevation.IsElevated) return Log("Applying tuning from the helper needs administrator rights.");
        var sw = Stopwatch.StartNew();
        try
        {
            // Debounce: a flapping USB-C charger fires several AC/battery events within seconds, and every transition
            // also makes the display driver reconfigure. Wait until the power source has been stable for 8 s.
            bool ac = WaitForStablePowerSource(TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(60));
            // Going to battery downgrades (low GPU clock lock, passive cooling): only after 45 s on battery, so a brief
            // unplug or a flaky USB-C connection does not throttle a running job. Returning to AC stays fast.
            if (!ac) ac = WaitForStablePowerSource(BatteryDebounce, TimeSpan.FromSeconds(90));
            // Sustained-performance re-send request: every guard is re-checked here on the elevated side. The normal apply
            // below still runs (a stale request must never skip it); its fan/GPU steps are no-ops when already active.
            if (File.Exists(Sustained.ReassertGate.RequestPath) && Sustained.ReassertGate.HandlePending(ac) is string sustained)
                Log($"{sustained} [{(ac ? "AC" : "battery")}, {sw.ElapsedMilliseconds} ms]");
            else Sustained.ReassertGate.RecordBattery();   // read-only; lets the app show the battery temperature
            Sustained.ReassertGate.RemoveLegacyRequest();
            var cfg = AppConfig.Load();
            if (cfg.Suspended)
            {
                // Exit from the tray or "Restore Windows defaults": driver defaults too, and no auto-switch.
                string gpu = ApplyGpuCap(cfg);
                var thermal = ModeManager.ApplyThermalPreset(selection: null);
                string d = Log($"Windows defaults (exit/restore): {gpu}" +
                               (thermal is not null ? "; " + thermal.Message : "") +
                               $" [{(ac ? "AC" : "battery")}, {sw.ElapsedMilliseconds} ms]");
                return WaitForPendingGpu(sw) ?? d;
            }
            if (cfg.AutoSwitch)
            {
                string want = cfg.ProfileFor(ac);
                if (!want.Equals(cfg.CurrentMode, StringComparison.OrdinalIgnoreCase) && cfg.Find(want) is { } target)
                {
                    // Windows settings are applied first; the GPU step is time-boxed (see GpuTuning.CallTimeout).
                    var steps = Power.ModeManager.ApplyWithResultsAsync(cfg, target, remember: false).GetAwaiter().GetResult();
                    var problems = steps.Where(s => s.Status != Power.ProfileStepStatus.Applied).Select(s => s.Message).ToList();
                    string result = Log($"auto-switch ({(ac ? "AC" : "battery")}) -> '{target.Name}'{(problems.Count == 0 ? ": OK" : ": " + string.Join(" | ", problems))} [{sw.ElapsedMilliseconds} ms]");
                    return WaitForPendingGpu(sw) ?? result;
                }
            }
            string cap = ApplyGpuCap(cfg);
            // Firmware may reset its active thermal preset across hibernate.
            var applied = ModeManager.ApplyThermalPreset(cfg.Find(cfg.CurrentMode)?.ThermalPreset);
            // A run that changed nothing is logged at most once an hour (see LogUnchanged).
            bool unchanged = (cap.EndsWith(AlreadyActive, StringComparison.Ordinal) || cap.EndsWith(NoCapSetting, StringComparison.Ordinal))
                             && applied is null or { Unchanged: true };
            string capLine = $"{cap} [{(ac ? "AC" : "battery")}, {sw.ElapsedMilliseconds} ms]";
            string? presetLine = applied is null ? null : $"profile '{cfg.CurrentMode}': {applied.Message}";
            string r;
            if (unchanged) r = LogUnchanged(presetLine is null ? capLine : $"{capLine} | {presetLine}");
            else
            {
                r = Log(capLine);
                if (presetLine is not null) r = Log(presetLine);
            }
            return WaitForPendingGpu(sw) ?? r;
        }
        catch (Exception e)
        {
            return Log($"error: {e.GetType().Name}: {e.Message} [{sw.ElapsedMilliseconds} ms]");
        }
    }

    /// <summary>
    /// A GPU clock call that timed out is still running inside the driver (GPU power-gated on battery). Everything else
    /// is already applied and logged; wait for the driver to finish so the outcome is logged and the process exits cleanly.
    /// </summary>
    static string? WaitForPendingGpu(Stopwatch sw)
    {
        if (GpuTuning.Pending is not { } pending) return null;
        bool done = pending.Wait(TimeSpan.FromSeconds(150));
        return Log(done ? $"  GPU clock call finished after {sw.Elapsed.TotalSeconds:0} s: {GpuTuning.Describe(pending.Result)}"
                        : $"  GPU clock call still blocked after {sw.Elapsed.TotalSeconds:0} s; it will complete when the GPU wakes");
    }

    public static string LogPath => Path.Combine(AppConfig.LogFolder, "tuning-helper.log");
    /// <summary>The log is moved to tuning-helper.log.1 (replacing the previous one) when it passes this size.</summary>
    public const long MaxLogBytes = 1024 * 1024;
    const string AlreadyActive = "already active, skipped", NoCapSetting = "no GPU cap setting, left unchanged";

    static string Log(string result)
    {
        try
        {
            Directory.CreateDirectory(AppConfig.LogFolder);
            // Rotation is best effort: a locked .1 file must not stop the line below from being written.
            try { if (new FileInfo(LogPath) is { Exists: true, Length: > MaxLogBytes }) File.Move(LogPath, LogPath + ".1", overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            File.AppendAllText(LogPath, $"{DateTime.Now:o} {result}{Environment.NewLine}");
        }
        catch { }
        return result;
    }

    /// <summary>
    /// For runs that changed nothing: written only when the log has been quiet for an hour. Under load the app starts a
    /// run every 2 minutes just to read the battery temperature, and each one logged two "already active" lines (97 % of
    /// a 1 MB log by 2026-12-09), burying the lines that record a change.
    /// </summary>
    /// <remarks>The run is still recorded in helper-state.json (<see cref="HelperState.LastQuietRun"/>), which
    /// `spark service status` prints, so re-applying a setting that is already active still gets a dated answer.</remarks>
    static string LogUnchanged(string result)
    {
        HelperState.Update(s => s.LastQuietRun = new(DateTime.Now, result));
        try { if (DateTime.Now - File.GetLastWriteTime(LogPath) < TimeSpan.FromHours(1)) return result; }
        catch { }
        return Log(result);
    }

    public static readonly TimeSpan BatteryDebounce = TimeSpan.FromSeconds(45);

    static bool WaitForStablePowerSource(TimeSpan stable, TimeSpan max)
    {
        var total = Stopwatch.StartNew();
        bool state = Power.ModeManager.OnAc();
        var since = Stopwatch.StartNew();
        while (since.Elapsed < stable && total.Elapsed < max)
        {
            Thread.Sleep(500);
            bool now = Power.ModeManager.OnAc();
            if (now != state) { state = now; since.Restart(); }
        }
        return state;
    }

    /// <summary>
    /// Locked clocks persist until reboot, driver reset or (to be safe) standby. Skip the driver call when the same cap
    /// was already applied after the last boot and the last Modern Standby exit: every NVML locked-clocks call during a
    /// display transition is a chance to extend a stall.
    /// </summary>
    static bool AlreadyApplied(uint cap)
    {
        if (HelperState.Load().GpuCapApplied is not { } a || a.Mhz != cap) return false;
        var boot = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        if (a.At < boot) return false;
        var standbyExit = Diagnostics.EventReport.LastStandbyExit();
        return standbyExit is null || a.At > standbyExit.Value;
    }

    static string ApplyGpuCap(AppConfig cfg)
    {
        var mode0 = cfg.Suspended ? null : cfg.Find(cfg.CurrentMode);
        uint want = mode0 is null ? 0 : mode0.GpuMaxClockMHz ?? uint.MaxValue;
        if (want != uint.MaxValue && AlreadyApplied(want))
            return $"profile '{cfg.CurrentMode}': GPU cap {(want == 0 ? "none" : $"{want} MHz")} {AlreadyActive}";
        string res = ApplyGpuCapCore(cfg);
        if (want != uint.MaxValue && res.EndsWith("OK")) HelperState.Set(new GpuCapState(want, DateTime.Now));
        return res;
    }

    static string ApplyGpuCapCore(AppConfig cfg)
    {
        var mode = cfg.Suspended ? null : cfg.Find(cfg.CurrentMode);
        // No matching profile (e.g. "Windows" after Restore) means: driver defaults, i.e. uncapped.
        uint? cap = mode is null ? 0 : mode.GpuMaxClockMHz;
        string result = cap switch
        {
            null => $"profile '{cfg.CurrentMode}': {NoCapSetting}",
            0 => $"profile '{cfg.CurrentMode}': GPU uncapped -> {GpuTuning.Describe(GpuTuning.ResetClocks())}",
            _ => $"profile '{cfg.CurrentMode}': GPU cap {cap} MHz -> {GpuTuning.Describe(GpuTuning.LockClocks(0, cap.Value))}",
        };
        return result;
    }

    /// <summary>
    /// Runs schtasks.exe from System32 by full path. Install and uninstall run elevated, possibly from a portable,
    /// user-writable folder, and a bare name is looked up in the application folder first.
    /// </summary>
    static (int Code, string Output) Schtasks(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe")) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o.Trim());
    }
}
