using SparkHelper.Core.Config;
using SparkHelper.Core.NvApp;

namespace SparkHelper.Core.Power;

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
    public static async Task<List<string>> ApplyAsync(AppConfig cfg, ModeProfile mode, bool remember = true)
    {
        if (remember)
        {
            if (OnAc()) cfg.AcProfile = mode.Name; else cfg.BatteryProfile = mode.Name;
        }
        var log = new List<string>();
        var orig = cfg.Originals ?? OriginalSettings.Capture();

        var overlay = PowerControl.ParseOverlay(mode.Overlay);
        log.Add(Step($"Power mode -> {overlay}", PowerControl.SetOverlay(overlay)));
        log.Add(Step($"CPU max (AC) -> {mode.CpuMaxAc}%", PowerControl.SetCpuMax(true, mode.CpuMaxAc)));
        log.Add(Step($"CPU max (battery) -> {mode.CpuMaxDc}%", PowerControl.SetCpuMax(false, mode.CpuMaxDc)));
        var bAc = mode.BoostAc ?? orig.BoostAc; var bDc = mode.BoostDc ?? orig.BoostDc;
        log.Add(Step($"CPU boost (AC) -> {bAc}", PowerControl.SetBoost(true, bAc)));
        log.Add(Step($"CPU boost (battery) -> {bDc}", PowerControl.SetBoost(false, bDc)));
        var cAc = mode.CoolingAc ?? orig.CoolingAc ?? CoolingPolicy.Active;
        var cDc = mode.CoolingDc ?? orig.CoolingDc ?? CoolingPolicy.Passive;
        log.Add(Step($"Cooling policy (AC) -> {cAc}", PowerControl.SetCooling(true, cAc)));
        log.Add(Step($"Cooling policy (battery) -> {cDc}", PowerControl.SetCooling(false, cDc)));

        // CPPC: EPP and frequency cap. A mode value applies to both core classes; null restores each class's original.
        foreach (bool ac in new[] { true, false })
        {
            string where = ac ? "AC" : "battery";
            uint? epp = ac ? mode.EppAc : mode.EppDc;
            uint eppE = epp ?? (ac ? orig.EppEAc : orig.EppEDc) ?? 30, eppP = epp ?? (ac ? orig.EppPAc : orig.EppPDc) ?? 30;
            log.Add(Step($"EPP ({where}) -> E {eppE} / P {eppP}", PowerControl.SetEpp(ac, eppE, false) | PowerControl.SetEpp(ac, eppP, true)));
            uint? f = ac ? mode.CpuFreqMaxAc : mode.CpuFreqMaxDc;
            uint fE = f ?? (ac ? orig.FreqMaxEAc : orig.FreqMaxEDc) ?? 0, fP = f ?? (ac ? orig.FreqMaxPAc : orig.FreqMaxPDc) ?? 0;
            log.Add(Step($"CPU freq cap ({where}) -> {(fE == 0 && fP == 0 ? "none" : $"E {fE} / P {fP} MHz")}",
                PowerControl.SetCpuFreqMax(ac, fE, false) | PowerControl.SetCpuFreqMax(ac, fP, true)));
        }

        if (mode.BatteryBoost is bool bb)
        {
            try
            {
                using var nv = new NvAppClient();
                log.Add(await nv.ConnectAsync() ? $"Battery Boost -> {(bb ? "on" : "off")}: {await nv.SetBatteryBoostAsync(bb)}"
                                                : "Battery Boost: NVIDIA app MCP server not reachable");
            }
            catch (Exception e) { log.Add($"Battery Boost: {e.Message}"); }
        }

        if (cfg.AutoRefreshRate)
            log.Add(DisplayRefresh.Apply(mode.Name.Equals("Battery Saver", StringComparison.OrdinalIgnoreCase) ? "60" : "max"));

        cfg.CurrentMode = mode.Name;
        cfg.Save();

        // GPU clock cap needs admin: apply directly when elevated, otherwise via the installed helper task (no UAC).
        if (mode.GpuMaxClockMHz is uint cap)
        {
            string what = cap == 0 ? "GPU clock -> uncapped" : $"GPU clock cap -> {cap} MHz";
            if (Elevation.IsElevated)
            {
                int rc = cap == 0 ? Tuning.GpuTuning.ResetClocks() : Tuning.GpuTuning.LockClocks(0, cap);
                if (rc == 0) { cfg.GpuCapApplied = new GpuCapState(cap, DateTime.Now); cfg.Save(); }
                log.Add($"{what}: {Tuning.GpuTuning.Describe(rc)}");
            }
            else if (Service.TuningHelper.TriggerApply())
                log.Add($"{what}: OK (via tuning helper)");
            else
                log.Add($"{what}: skipped - install the tuning helper once (spark service install, or Tuning > Install helper)");
        }
        return log;
    }

    /// <summary>Puts every Windows setting SparkHelper touches back to what it found on first run.</summary>
    public static List<string> RestoreWindowsDefaults(AppConfig cfg)
    {
        var o = cfg.Originals ?? throw new InvalidOperationException("No captured originals.");
        cfg.CurrentMode = "Windows";
        cfg.Save();
        string gpu = Elevation.IsElevated ? $"GPU clocks reset: {Tuning.GpuTuning.Describe(Tuning.GpuTuning.ResetClocks())}"
                   : Service.TuningHelper.TriggerApply() ? "GPU clocks reset: OK (via tuning helper)"
                   : "GPU clocks: unchanged (no helper; reboot also resets them)";
        return new()
        {
            gpu,
            Step($"Power mode -> {o.Overlay}", PowerControl.SetOverlay(PowerControl.ParseOverlay(o.Overlay))),
            Step($"CPU max -> {o.CpuMaxAc}/{o.CpuMaxDc}%", PowerControl.SetCpuMax(true, o.CpuMaxAc) | PowerControl.SetCpuMax(false, o.CpuMaxDc)),
            Step($"CPU boost -> {o.BoostAc}/{o.BoostDc}", PowerControl.SetBoost(true, o.BoostAc) | PowerControl.SetBoost(false, o.BoostDc)),
            Step($"Lid action -> {o.LidAc}/{o.LidDc}", PowerControl.SetLid(true, o.LidAc) | PowerControl.SetLid(false, o.LidDc)),
            Step($"Cooling policy -> {o.CoolingAc ?? CoolingPolicy.Active}/{o.CoolingDc ?? CoolingPolicy.Passive}",
                PowerControl.SetCooling(true, o.CoolingAc ?? CoolingPolicy.Active) | PowerControl.SetCooling(false, o.CoolingDc ?? CoolingPolicy.Passive)),
            Step($"EPP -> E {o.EppEAc}/{o.EppEDc}, P {o.EppPAc}/{o.EppPDc}",
                PowerControl.SetEpp(true, o.EppEAc ?? 30, false) | PowerControl.SetEpp(false, o.EppEDc ?? 30, false) |
                PowerControl.SetEpp(true, o.EppPAc ?? 30, true) | PowerControl.SetEpp(false, o.EppPDc ?? 30, true)),
            Step($"CPU freq cap -> E {o.FreqMaxEAc}/{o.FreqMaxEDc}, P {o.FreqMaxPAc}/{o.FreqMaxPDc} MHz (0 = none)",
                PowerControl.SetCpuFreqMax(true, o.FreqMaxEAc ?? 0, false) | PowerControl.SetCpuFreqMax(false, o.FreqMaxEDc ?? 0, false) |
                PowerControl.SetCpuFreqMax(true, o.FreqMaxPAc ?? 0, true) | PowerControl.SetCpuFreqMax(false, o.FreqMaxPDc ?? 0, true)),
        };
    }

    static string Step(string what, uint status) => $"{what}: " + status switch
    {
        0 => "OK",
        PowerControl.StatusEnergySaver => "skipped - Windows Energy Saver is on (it forces Efficiency; turn it off in Quick Settings)",
        _ => $"failed (0x{status:X})",
    };
}
