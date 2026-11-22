using SparkHelper.Core.Config;
using SparkHelper.Core.NvApp;

namespace SparkHelper.Core.Power;

public static class ModeManager
{
    /// <summary>Applies a mode and returns a human-readable log of each step.</summary>
    public static async Task<List<string>> ApplyAsync(AppConfig cfg, ModeProfile mode)
    {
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

        cfg.CurrentMode = mode.Name;
        cfg.Save();
        return log;
    }

    /// <summary>Puts every Windows setting SparkHelper touches back to what it found on first run.</summary>
    public static List<string> RestoreWindowsDefaults(AppConfig cfg)
    {
        var o = cfg.Originals ?? throw new InvalidOperationException("No captured originals.");
        cfg.CurrentMode = "Windows";
        cfg.Save();
        return new()
        {
            Step($"Power mode -> {o.Overlay}", PowerControl.SetOverlay(PowerControl.ParseOverlay(o.Overlay))),
            Step($"CPU max -> {o.CpuMaxAc}/{o.CpuMaxDc}%", PowerControl.SetCpuMax(true, o.CpuMaxAc) | PowerControl.SetCpuMax(false, o.CpuMaxDc)),
            Step($"CPU boost -> {o.BoostAc}/{o.BoostDc}", PowerControl.SetBoost(true, o.BoostAc) | PowerControl.SetBoost(false, o.BoostDc)),
            Step($"Lid action -> {o.LidAc}/{o.LidDc}", PowerControl.SetLid(true, o.LidAc) | PowerControl.SetLid(false, o.LidDc)),
            Step($"Cooling policy -> {o.CoolingAc ?? CoolingPolicy.Active}/{o.CoolingDc ?? CoolingPolicy.Passive}",
                PowerControl.SetCooling(true, o.CoolingAc ?? CoolingPolicy.Active) | PowerControl.SetCooling(false, o.CoolingDc ?? CoolingPolicy.Passive)),
        };
    }

    static string Step(string what, uint status) => $"{what}: " + status switch
    {
        0 => "OK",
        PowerControl.StatusEnergySaver => "skipped - Windows Energy Saver is on (it forces Efficiency; turn it off in Quick Settings)",
        _ => $"failed (0x{status:X})",
    };
}
