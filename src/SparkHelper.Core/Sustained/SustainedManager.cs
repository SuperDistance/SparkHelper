using SparkHelper.Core.Config;

namespace SparkHelper.Core.Sustained;

/// <summary>Mode changes shared by the tray app and the CLI.</summary>
public static class SustainedManager
{
    /// <summary>Sets the mode. OEM Performance and Experimental make the current profile use the provider’s performance preset.</summary>
    public static (AppConfig Cfg, string Message, bool Success) SetMode(SustainedMode mode, SustainedSupport support)
    {
        if (mode != SustainedMode.MonitorOnly && !support.Available)
            return (AppConfig.Load(), $"Not available: {support.Compatibility.Reason}", false);
        var provider = support.Provider;
        bool profileChanged = false;
        string? refusal = null;
        var cfg = AppConfig.Update(c => (profileChanged, refusal) = SelectMode(c, mode, support));
        if (refusal is not null) return (cfg, refusal, false);
        string msg = mode switch
        {
            SustainedMode.MonitorOnly => "Monitor only: no firmware writes from this feature.",
            SustainedMode.OemPerformance => $"OEM Performance: {provider!.PerformancePreset.PresetId} thermal preset selected once.",
            _ => cfg.Sustained.ForProvider(provider!.Id).WritesEnabled
                ? "Experimental sustained performance: active (re-sends the profile when the decline is detected)."
                : "Experimental sustained performance: dry run logs recovery decisions. Automatic re-sends are off.",
        };
        if (profileChanged)
            msg += Service.TuningHelper.TriggerApply() ? $" Performance preset saved to '{cfg.CurrentMode}' and queued through the tuning helper." : $" Performance preset saved to '{cfg.CurrentMode}'. Install or check the tuning helper to apply it.";
        return (cfg, msg, true);
    }

    internal static (bool ProfileChanged, string? Refusal) SelectMode(AppConfig cfg, SustainedMode mode, SustainedSupport support)
    {
        if (mode == SustainedMode.MonitorOnly) { cfg.Sustained.Mode = mode; return (false, null); }
        if (!support.Available) return (false, support.Compatibility.Reason);
        var provider = support.Provider!;
        var profile = cfg.Find(cfg.CurrentMode);
        if (profile is null || !provider.Recognizes(profile.ThermalPreset))
            return (false, $"Choose a compatible thermal preset for the current profile before enabling {provider.Id} sustained performance.");
        cfg.Sustained.Mode = mode;
        if (cfg.Suspended || profile.ThermalPreset == provider.PerformancePreset) return (false, null);
        profile.ThermalPreset = provider.PerformancePreset;
        return (true, null);
    }

    /// <summary>Records the user's explicit approval (or withdrawal) of real writes. Withdrawal forces dry run.</summary>
    public static AppConfig SetApproval(SustainedSupport? support, bool approved, bool dryRun) => AppConfig.Update(c =>
    {
        if (approved && support?.Available != true) throw new InvalidOperationException("Approval requires a validated sustained provider.");
        c.Sustained.ApprovedProviderId = approved ? support!.Provider!.Id : null;
        c.Sustained.ExperimentalApproved = approved;
        c.Sustained.DryRun = !approved || dryRun;
    });

    /// <summary>Emergency stop: monitor only, approval withdrawn, dry run on. Takes effect for the app and the helper.</summary>
    public static AppConfig EmergencyStop()
    {
        try { File.Delete(ReassertGate.RequestPath); } catch { }
        return AppConfig.Update(c => { c.Sustained.Mode = SustainedMode.MonitorOnly; c.Sustained.ApprovedProviderId = null; c.Sustained.ExperimentalApproved = false; c.Sustained.DryRun = true; });
    }
}
