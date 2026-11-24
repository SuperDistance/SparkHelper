using SparkHelper.Core.Config;
using SparkHelper.Core.NvApp;

namespace SparkHelper.Core.Power;

public enum ProfileStepStatus { Applied, Queued, Skipped, Failed }

public sealed record ProfileApplyStep(string Setting, ProfileStepStatus Status, string Message);

public static class ModeManager
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct SystemPowerStatus { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SystemPowerStatus s);

    /// <summary>
    /// True when the system is on AC (or has no battery). Uses GetSystemPowerStatus, which flips with the power-source
    /// event; the battery fuel gauge can lag a few seconds behind it.
    /// </summary>
    public static bool OnAc()
    {
        if (GetSystemPowerStatus(out var s) && s.ACLineStatus is 0 or 1) return s.ACLineStatus == 1;
        return Sensors.SensorHub.ReadBattery() is not { AcOnline: false };
    }

    /// <summary>
    /// Applies a mode and returns a human-readable log of each step. A user choice (<paramref name="remember"/>)
    /// becomes the profile for the current power source, like G-Helper's per-source modes.
    /// </summary>
    public static async Task<List<string>> ApplyAsync(AppConfig cfg, ModeProfile mode, bool remember = true) =>
        (await ApplyWithResultsAsync(cfg, mode, remember)).Select(step => step.Message).ToList();

    public static async Task<List<ProfileApplyStep>> ApplyWithResultsAsync(AppConfig cfg, ModeProfile mode, bool remember = true)
    {
        bool onAc = OnAc();
        var log = new List<ProfileApplyStep>();
        var orig = cfg.Originals ?? OriginalSettings.Capture();
        void Add(string setting, string message, uint status) => log.Add(new(setting, status switch
        {
            0 => ProfileStepStatus.Applied,
            PowerControl.StatusEnergySaver => ProfileStepStatus.Skipped,
            _ => ProfileStepStatus.Failed,
        }, Step(message, status)));

        // One power-scheme re-activation for the whole profile (not one per value), and none if nothing changed.
        using (PowerControl.BeginBatch())
        {
        var overlay = PowerControl.ParseOverlay(mode.Overlay);
        Add("overlay", $"Power mode -> {overlay}", PowerControl.SetOverlay(overlay));
        Add("cpuMaxAc", $"CPU max (AC) -> {mode.CpuMaxAc}%", PowerControl.SetCpuMax(true, mode.CpuMaxAc));
        Add("cpuMaxDc", $"CPU max (battery) -> {mode.CpuMaxDc}%", PowerControl.SetCpuMax(false, mode.CpuMaxDc));
        var bAc = mode.BoostAc ?? orig.BoostAc; var bDc = mode.BoostDc ?? orig.BoostDc;
        Add("boostAc", $"CPU boost (AC) -> {bAc}", PowerControl.SetBoost(true, bAc));
        Add("boostDc", $"CPU boost (battery) -> {bDc}", PowerControl.SetBoost(false, bDc));
        var cAc = ResolveCooling(true, mode.CoolingAc, orig);
        var cDc = ResolveCooling(false, mode.CoolingDc, orig);
        Add("coolingAc", $"Cooling policy (AC) -> {cAc}", PowerControl.SetCooling(true, cAc));
        Add("coolingDc", $"Cooling policy (battery) -> {cDc}", PowerControl.SetCooling(false, cDc));

        // CPPC: EPP and frequency cap. A mode value applies to both core classes; null restores each class's original.
        foreach (bool ac in new[] { true, false })
        {
            string where = ac ? "AC" : "battery";
            string suffix = ac ? "Ac" : "Dc";
            uint? epp = ac ? mode.EppAc : mode.EppDc;
            uint eppE = epp ?? (ac ? orig.EppEAc : orig.EppEDc) ?? 30, eppP = epp ?? (ac ? orig.EppPAc : orig.EppPDc) ?? 30;
            Add("epp" + suffix, $"EPP ({where}) -> E {eppE} / P {eppP}", PowerControl.SetEpp(ac, eppE, false) | PowerControl.SetEpp(ac, eppP, true));
            uint? f = ac ? mode.CpuFreqMaxAc : mode.CpuFreqMaxDc;
            uint fE = f ?? (ac ? orig.FreqMaxEAc : orig.FreqMaxEDc) ?? 0, fP = f ?? (ac ? orig.FreqMaxPAc : orig.FreqMaxPDc) ?? 0;
            Add("cpuFreqMax" + suffix, $"CPU freq cap ({where}) -> {(fE == 0 && fP == 0 ? "none" : $"E {fE} / P {fP} MHz")}",
                PowerControl.SetCpuFreqMax(ac, fE, false) | PowerControl.SetCpuFreqMax(ac, fP, true));
        }
        }

        if (mode.BatteryBoost is bool bb)
        {
            try
            {
                using var nv = new NvAppClient();
                if (await nv.ConnectAsync())
                {
                    var (succeeded, message) = await nv.SetBatteryBoostWithResultAsync(bb);
                    log.Add(new("batteryBoost", succeeded ? ProfileStepStatus.Applied : ProfileStepStatus.Failed,
                        $"Battery Boost -> {(bb ? "on" : "off")}: {message}"));
                }
                else log.Add(new("batteryBoost", ProfileStepStatus.Skipped, "Battery Boost: NVIDIA app MCP server not reachable"));
            }
            catch (Exception e) { log.Add(new("batteryBoost", ProfileStepStatus.Failed, $"Battery Boost: {e.Message}")); }
        }

        // Display modes belong to the user's desktop; the tuning helper task runs in session 0 and leaves this to the app.
        if (cfg.AutoRefreshRate && System.Diagnostics.Process.GetCurrentProcess().SessionId != 0)
            log.Add(DisplayRefresh.ApplyWithResult(mode.Name.Equals("Battery Saver", StringComparison.OrdinalIgnoreCase) ? "60" : "max"));

        // Save only what this call owns (read-modify-write), so a stale in-memory copy cannot undo other changes.
        var saved = AppConfig.Update(c =>
        {
            if (remember) { if (onAc) c.AcProfile = mode.Name; else c.BatteryProfile = mode.Name; }
            c.CurrentMode = mode.Name;
            c.Suspended = false;
        });
        cfg.CurrentMode = mode.Name; cfg.AcProfile = saved.AcProfile; cfg.BatteryProfile = saved.BatteryProfile; cfg.Suspended = false;

        // GPU clock cap needs admin: apply directly when elevated, otherwise via the installed helper task (no UAC).
        bool helperTriggered = false;
        if (mode.GpuMaxClockMHz is uint cap)
        {
            string what = cap == 0 ? "GPU clock -> uncapped" : $"GPU clock cap -> {cap} MHz";
            if (Elevation.IsElevated)
            {
                int rc = cap == 0 ? Tuning.GpuTuning.ResetClocks() : Tuning.GpuTuning.LockClocks(0, cap);
                if (rc == 0) HelperState.Set(new GpuCapState(cap, DateTime.Now));
                var status = rc == 0 ? ProfileStepStatus.Applied : ProfileStepStatus.Failed;
                log.Add(new("gpuMaxClockMHz", status, $"{what}: {Tuning.GpuTuning.Describe(rc)}"));
            }
            else
            {
                helperTriggered = Service.TuningHelper.TriggerApply();
                log.Add(helperTriggered
                    ? new("gpuMaxClockMHz", ProfileStepStatus.Queued, $"{what}: queued through the tuning helper")
                    : new("gpuMaxClockMHz", ProfileStepStatus.Skipped,
                        $"{what}: skipped - install the tuning helper or check its scheduled task"));
            }
        }

        // Firmware fan mode (HP thermal profile) also needs admin; the helper run triggered above applies it too.
        if (Platform.HpThermalProfile.IsPresent)
            log.Add(ApplyFanMode(mode.FanMode ?? Platform.FirmwareThermal.Adaptive, helperTriggered));
        else if (mode.FanMode is not null)
            log.Add(new("fanMode", ProfileStepStatus.Skipped, "Compatible HP firmware interface unavailable."));
        return log;
    }

    static ProfileApplyStep ApplyFanMode(Platform.FirmwareThermal fan, bool helperAlreadyTriggered)
    {
        if (Elevation.IsElevated) return Platform.HpThermalProfile.ApplyWithResult(fan);
        if (helperAlreadyTriggered || Service.TuningHelper.TriggerApply())
            return new("fanMode", ProfileStepStatus.Queued, $"Fan mode -> {fan}: queued through the tuning helper");
        return new("fanMode", ProfileStepStatus.Skipped,
            $"Fan mode -> {fan}: skipped - install the tuning helper or check its scheduled task");
    }

    /// <summary>Saves the current profile's firmware fan mode (null = firmware default) and applies it.</summary>
    public static string SaveFanMode(AppConfig cfg, Platform.FirmwareThermal? fan) => SaveFanModeWithResult(cfg, fan).Message;

    /// <summary>Saves the fan mode and reports whether it was applied, queued, skipped or failed.</summary>
    public static ProfileApplyStep SaveFanModeWithResult(AppConfig cfg, Platform.FirmwareThermal? fan, string? expectedProfile = null)
    {
        if (!Platform.HpThermalProfile.IsPresent) throw new InvalidOperationException("This laptop exposes no firmware fan mode SparkHelper supports.");
        var stored = fan == Platform.FirmwareThermal.Adaptive ? null : fan;
        string? name = null;
        AppConfig.Update(c =>
        {
            if (expectedProfile is not null && !string.Equals(expectedProfile, c.CurrentMode, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The active profile changed. Select the fan mode again.");
            var mode = c.Find(c.CurrentMode) ?? throw new InvalidOperationException("Select a SparkHelper profile to edit its fan mode.");
            mode.FanMode = stored;
            name = mode.Name;
        });
        if (cfg.Find(name!) is { } mine) mine.FanMode = stored;
        var result = ApplyFanMode(fan ?? Platform.FirmwareThermal.Adaptive, helperAlreadyTriggered: false);
        return result with { Message = $"Saved to {name}. {result.Message}" };
    }

    internal static CoolingPolicy ResolveCooling(bool ac, CoolingPolicy? policy, OriginalSettings? originals) =>
        policy ?? (ac ? originals?.CoolingAc ?? CoolingPolicy.Active : originals?.CoolingDc ?? CoolingPolicy.Passive);

    public static string SaveCoolingPolicy(bool ac, CoolingPolicy? policy, string? expectedProfile = null)
    {
        // Both the tray app and CLI can change the two values in the same profile file.
        using var mutex = new Mutex(false, @"Local\SparkHelper.CoolingPolicy");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("Another cooling policy change is in progress.");
        }
        catch (AbandonedMutexException) { } // This thread owns the lock after the previous process exited.

        try
        {
            var cfg = AppConfig.Load();
            if (expectedProfile is not null && !string.Equals(expectedProfile, cfg.CurrentMode, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The active profile changed. Select the cooling policy again.");
            return SetProfileCooling(cfg, ac, policy);
        }
        finally { mutex.ReleaseMutex(); }
    }

    static string SetProfileCooling(AppConfig cfg, bool ac, CoolingPolicy? policy)
    {
        var mode = cfg.Find(cfg.CurrentMode) ?? throw new InvalidOperationException("Select a SparkHelper profile to edit its cooling policy.");
        var previous = PowerControl.GetCooling(ac) ?? throw new InvalidOperationException("Windows cooling policy is unavailable for this power source.");
        var effective = ResolveCooling(ac, policy, cfg.Originals);
        uint status = PowerControl.SetCooling(ac, effective);
        if (status != 0) throw new System.ComponentModel.Win32Exception((int)status);

        var previousOverride = ac ? mode.CoolingAc : mode.CoolingDc;
        if (previousOverride != policy)
        {
            if (ac) mode.CoolingAc = policy; else mode.CoolingDc = policy;
            try
            {
                AppConfig.Update(c =>
                {
                    var m = c.Find(mode.Name) ?? throw new InvalidOperationException("The profile was removed.");
                    if (ac) m.CoolingAc = policy; else m.CoolingDc = policy;
                });
            }
            catch
            {
                if (ac) mode.CoolingAc = previousOverride; else mode.CoolingDc = previousOverride;
                if (PowerControl.GetCooling(ac) == effective) PowerControl.SetCooling(ac, previous);
                throw;
            }
        }
        return $"{mode.Name} · {(ac ? "AC" : "battery")} cooling set to {effective}";
    }

    /// <summary>
    /// Puts every Windows setting SparkHelper touches back to what it found on first run, and (through the tuning helper)
    /// uncaps the GPU and returns the firmware fan mode to Adaptive. Both forms set <see cref="AppConfig.Suspended"/> so
    /// nothing auto-switches back. With <paramref name="forExit"/> the profile choice is kept and the app re-applies it on
    /// its next start; otherwise the current profile becomes "Windows" (stays until the user picks a profile) and the lid
    /// toggle is cleared.
    /// </summary>
    public static List<string> RestoreWindowsDefaults(AppConfig cfg, bool forExit = false)
    {
        var o = cfg.Originals ?? throw new InvalidOperationException("No captured originals.");
        // Suspended stops the tuning helper (and the app) from auto-switching straight back to a profile: the helper run
        // triggered below would otherwise see "no profile" on AC and re-apply the AC profile within seconds.
        var saved = AppConfig.Update(c =>
        {
            c.Suspended = true;
            if (!forExit) { c.CurrentMode = "Windows"; c.LidKeepOn = false; }
        });
        cfg.CurrentMode = saved.CurrentMode; cfg.Suspended = saved.Suspended; cfg.LidKeepOn = saved.LidKeepOn;
        bool elevated = Elevation.IsElevated;
        bool queued = !elevated && Service.TuningHelper.TriggerApply();
        string gpu = elevated ? $"GPU clocks reset: {Tuning.GpuTuning.Describe(Tuning.GpuTuning.ResetClocks())}"
                   : queued ? "GPU clock reset queued through the tuning helper"
                   : "GPU clock reset could not be queued through the tuning helper. Reboot to reset the clocks.";
        // The helper run above also resets the firmware fan mode (no profile -> firmware default).
        string? fan = !Platform.HpThermalProfile.IsPresent ? null
                    : elevated ? Platform.HpThermalProfile.Apply(Platform.FirmwareThermal.Adaptive)
                    : queued ? "Fan mode Adaptive queued through the tuning helper" : "Fan mode reset could not be queued through the tuning helper";
        // Auto refresh rate may have left the panel at 60 Hz (Battery Saver); give it its full rate back. Only from the
        // user's session: the helper task runs in session 0, where display modes are not the user's.
        string? display = cfg.AutoRefreshRate && System.Diagnostics.Process.GetCurrentProcess().SessionId != 0
            ? DisplayRefresh.Apply("max") : null;
        using var batch = PowerControl.BeginBatch();   // one scheme re-activation (synchronous method: same thread)
        return new List<string?>
        {
            gpu,
            fan,
            display,
            Step($"Power mode -> {o.Overlay}", PowerControl.SetOverlay(PowerControl.ParseOverlay(o.Overlay))),
            Step($"CPU max -> {o.CpuMaxAc}/{o.CpuMaxDc}%", PowerControl.SetCpuMax(true, o.CpuMaxAc) | PowerControl.SetCpuMax(false, o.CpuMaxDc)),
            Step($"CPU boost -> {o.BoostAc}/{o.BoostDc}", PowerControl.SetBoost(true, o.BoostAc) | PowerControl.SetBoost(false, o.BoostDc)),
            Step($"Lid action -> {o.LidAc}/{o.LidDc}", PowerControl.SetLid(true, o.LidAc) | PowerControl.SetLid(false, o.LidDc)),
            Step($"Cooling policy -> {ResolveCooling(true, null, o)}/{ResolveCooling(false, null, o)}",
                PowerControl.SetCooling(true, ResolveCooling(true, null, o)) | PowerControl.SetCooling(false, ResolveCooling(false, null, o))),
            Step($"EPP -> E {o.EppEAc}/{o.EppEDc}, P {o.EppPAc}/{o.EppPDc}",
                PowerControl.SetEpp(true, o.EppEAc ?? 30, false) | PowerControl.SetEpp(false, o.EppEDc ?? 30, false) |
                PowerControl.SetEpp(true, o.EppPAc ?? 30, true) | PowerControl.SetEpp(false, o.EppPDc ?? 30, true)),
            Step($"CPU freq cap -> E {o.FreqMaxEAc}/{o.FreqMaxEDc}, P {o.FreqMaxPAc}/{o.FreqMaxPDc} MHz (0 = none)",
                PowerControl.SetCpuFreqMax(true, o.FreqMaxEAc ?? 0, false) | PowerControl.SetCpuFreqMax(false, o.FreqMaxEDc ?? 0, false) |
                PowerControl.SetCpuFreqMax(true, o.FreqMaxPAc ?? 0, true) | PowerControl.SetCpuFreqMax(false, o.FreqMaxPDc ?? 0, true)),
        }.OfType<string>().ToList();
    }

    static string Step(string what, uint status) => $"{what}: " + status switch
    {
        0 => "OK",
        PowerControl.StatusEnergySaver => "skipped - Windows Energy Saver is on (it forces Efficiency; turn it off in Quick Settings)",
        _ => $"failed (0x{status:X})",
    };
}
