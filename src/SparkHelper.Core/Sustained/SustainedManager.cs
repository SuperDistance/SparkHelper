using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;

namespace SparkHelper.Core.Sustained;

/// <summary>Mode changes shared by the tray app and the CLI.</summary>
public static class SustainedManager
{
    public const string ApprovalText =
        "Experimental sustained performance re-sends HP's thermal-profile command (WMI 0x4C → \\_SB.WMID.STPS → EC 0x95) " +
        "whenever the GPU shows the platform power-policy decline, at most once per minimum interval, only on AC, only with " +
        "SoC temperature below the guard, and verifies each recovery. It keeps the SoC at its full OEM budget for longer, so " +
        "the laptop runs hotter (SoC up to ~95 °C under load) and the fans louder. HP firmware thermal protection stays active. " +
        "SparkHelper validated this undocumented firmware behaviour on the HP OmniBook X 14 with BIOS F.06.";

    /// <summary>Sets the mode. OEM Performance and Experimental make the current profile use the HP Performance thermal profile.</summary>
    public static (AppConfig Cfg, string Message) SetMode(SustainedMode mode, Compatibility compat)
    {
        if (mode != SustainedMode.MonitorOnly && !compat.ControlAllowed)
            return (AppConfig.Load(), $"Not available: {compat.Reason}");
        bool profileChanged = false, incompatiblePreset = false;
        var cfg = AppConfig.Update(c =>
        {
            var profile = c.Find(c.CurrentMode);
            if (mode != SustainedMode.MonitorOnly && profile?.ThermalPreset is not null && profile.FanMode is null)
            {
                incompatiblePreset = true;
                return;
            }
            c.Sustained.Mode = mode;
            if (mode != SustainedMode.MonitorOnly && !c.Suspended && profile is not null && profile.FanMode != FirmwareThermal.Performance)
            { profile.FanMode = FirmwareThermal.Performance; profileChanged = true; }
        });
        if (incompatiblePreset) return (cfg, "Choose a compatible HP thermal preset for the current profile before enabling HP sustained performance.");
        string msg = mode switch
        {
            SustainedMode.MonitorOnly => "Monitor only: no firmware writes from this feature.",
            SustainedMode.OemPerformance => "OEM Performance: HP Performance thermal profile selected once (no repeated writes).",
            _ => cfg.Sustained.Normalized().WritesEnabled
                ? "Experimental sustained performance: active (re-sends the profile when the decline is detected)."
                : "Experimental sustained performance: dry run logs recovery decisions. Automatic re-sends are off.",
        };
        if (profileChanged)
            msg += Service.TuningHelper.TriggerApply() ? $" Performance fan mode saved to '{cfg.CurrentMode}' and queued through the tuning helper." : $" Performance fan mode saved to '{cfg.CurrentMode}'. Install or check the tuning helper to apply it.";
        return (cfg, msg);
    }

    /// <summary>Records the user's explicit approval (or withdrawal) of real writes. Withdrawal forces dry run.</summary>
    public static AppConfig SetApproval(bool approved, bool dryRun) => AppConfig.Update(c =>
    {
        c.Sustained.ExperimentalApproved = approved;
        c.Sustained.DryRun = !approved || dryRun;
    });

    /// <summary>Emergency stop: monitor only, approval withdrawn, dry run on. Takes effect for the app and the helper.</summary>
    public static AppConfig EmergencyStop()
    {
        try { File.Delete(ReassertGate.RequestPath); } catch { }
        return AppConfig.Update(c => { c.Sustained.Mode = SustainedMode.MonitorOnly; c.Sustained.ExperimentalApproved = false; c.Sustained.DryRun = true; });
    }
}
