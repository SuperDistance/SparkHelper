namespace SparkHelper.Core.Sustained;

/// <summary>What the sustained-performance controller is allowed to do.</summary>
public enum SustainedMode
{
    /// <summary>Default: telemetry, diagnosis and history only. The feature itself never writes to firmware.</summary>
    MonitorOnly,
    /// <summary>Select the provider’s performance preset once (through the tuning helper); no repeated writes.</summary>
    OemPerformance,
    /// <summary>
    /// Opt-in: re-send the active thermal preset when the platform power-policy decline is detected, guarded by AC,
    /// thermal and rate limits. Writes happen only when <see cref="SustainedSettings.ExperimentalApproved"/> is set and
    /// <see cref="SustainedSettings.DryRun"/> is off; otherwise the controller only logs what it would do.
    /// </summary>
    Experimental,
}

/// <summary>
/// Persisted settings of the sustained-performance controller. Every number is clamped to a validated range by
/// <see cref="Normalized"/>, so a hand-edited config.json cannot remove a guard.
/// </summary>
public sealed class SustainedSettings
{
    public SustainedMode Mode { get; set; } = SustainedMode.MonitorOnly;
    /// <summary>The user explicitly approved the recovery operation for the named provider.</summary>
    public bool ExperimentalApproved { get; set; }
    /// <summary>Older versions recorded approval exclusively for the HP N1X recovery operation.</summary>
    public string? ApprovedProviderId { get; set; }

    public bool ApprovedFor(string? providerId) => ExperimentalApproved && providerId is not null &&
        string.Equals(ApprovedProviderId ?? HpN1xSustainedProvider.ProviderId, providerId, StringComparison.OrdinalIgnoreCase);

    public SustainedSettings ForProvider(string? providerId)
    {
        var settings = Normalized();
        settings.ExperimentalApproved = ApprovedFor(providerId);
        if (!settings.ExperimentalApproved) settings.DryRun = true;
        return settings;
    }

    /// <summary>Log the decisions without writing. On by default; turning it off requires approval.</summary>
    public bool DryRun { get; set; } = true;
    /// <summary>Telemetry sampling interval for the controller, seconds (2..10).</summary>
    public int SampleSec { get; set; } = 2;
    /// <summary>Minimum time between two profile writes, seconds (30..900).</summary>
    public int MinIntervalSec { get; set; } = 60;
    /// <summary>How long the decline signature must hold before a write, seconds (10..120).</summary>
    public int TriggerHoldSec { get; set; } = 10;
    /// <summary>After a write: how long to look for the recovery, seconds (10..60).</summary>
    public int VerifySec { get; set; } = 20;
    /// <summary>SoC temperature warning, °C (80..92).</summary>
    public double WarnC { get; set; } = 88;
    /// <summary>SoC temperature at which no writes are made, °C (85..95).</summary>
    public double SuspendC { get; set; } = 92;
    /// <summary>Writes are allowed again below this temperature (after <see cref="ResumeHoldSec"/>), °C (75..90).</summary>
    public double ResumeC { get; set; } = 85;
    public int ResumeHoldSec { get; set; } = 60;
    /// <summary>
    /// Battery pack temperature above which no writes are made, °C (40..50). Lithium-ion cells age noticeably faster
    /// above ~40-45 °C and charging is normally limited above ~45 °C. Writes resume 3 °C below.
    /// </summary>
    public double BatteryMaxC { get; set; } = 45;
    /// <summary>
    /// The charger pause, off by default (0). Set to 5..100: no automatic re-sends while the battery charges at this
    /// many watts or more, or while it loses charge on AC. A re-send raises GPU power by 30 to 40 W, and a small
    /// charger that is busy charging may cut out under that. Whatever this is set to, re-sends wait for 30 minutes
    /// after the charger has cut out.
    /// </summary>
    public double ChargerPauseW { get; set; }
    /// <summary>Settings a newer build wrote that this build does not know; kept so that saving does not drop them.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Unknown { get; set; }
    /// <summary>Consecutive failed recoveries before the controller faults and waits for the user (1..5).</summary>
    public int MaxFailures { get; set; } = 3;
    /// <summary>Hard cap on writes per hour (1..60).</summary>
    public int MaxWritesPerHour { get; set; } = 30;
    /// <summary>
    /// After a fault from re-sends that did not recover power, re-arm by itself once the GPU has been idle this long,
    /// minutes (0 = wait for the user; otherwise 2..120). An idle GPU is what clears the deeper platform floor that a
    /// re-send cannot lift. Faults from a failed write or an unresponsive helper always wait for the user.
    /// </summary>
    public int AutoRearmIdleMin { get; set; } = 5;
    /// <summary>
    /// The same kind of fault also re-arms after this many minutes while the GPU stays loaded, doubling after each busy
    /// re-arm that ends in another fault (×1, ×2, ×4, ×8) until a verified recovery (0 = off; otherwise 5..240). On
    /// 2026-12-07 an agent kept the GPU busy for 8 h after a fault, so the idle re-arm never came and the GPU sat at
    /// ~23 W under the 0x400 limit with no re-sends.
    /// </summary>
    public int AutoRearmBusyMin { get; set; } = 20;
    /// <summary>
    /// After a verified recovery, keep re-sending on the paced interval while the GPU stays loaded, instead of waiting for
    /// the next decline. Measured on the N1X (2026-11-26, GEMM): each re-send restores the full budget, but under load the
    /// decline restarts ~20 s later (56 → 41 W in 3 min); re-sends every 30 s held 53–55 W. A keep-alive write that changes
    /// nothing is logged as "held", never as a failure.
    /// </summary>
    public bool KeepAlive { get; set; } = true;
    /// <summary>
    /// Days of telemetry and event files kept in %APPDATA%\SparkHelper\sustained (0 = keep everything; otherwise 3..3650).
    /// A day of 2-s samples is about 5 MB, and nothing removed them before: 20 days had grown to 100 MB.
    /// </summary>
    public int KeepLogDays { get; set; } = 30;

    public SustainedSettings Normalized()
    {
        var s = (SustainedSettings)MemberwiseClone();
        s.SampleSec = Math.Clamp(SampleSec, 2, 10);
        s.MinIntervalSec = Math.Clamp(MinIntervalSec, 30, 900);
        s.TriggerHoldSec = Math.Clamp(TriggerHoldSec, 10, 120);
        s.VerifySec = Math.Clamp(VerifySec, 10, 60);
        s.SuspendC = Math.Clamp(SuspendC, 85, 95);
        s.WarnC = Math.Clamp(WarnC, 80, s.SuspendC);
        s.ResumeC = Math.Clamp(ResumeC, 75, Math.Min(90, s.SuspendC - 3));
        s.ResumeHoldSec = Math.Clamp(ResumeHoldSec, 30, 600);
        s.MaxFailures = Math.Clamp(MaxFailures, 1, 5);
        s.BatteryMaxC = Math.Clamp(BatteryMaxC, 40, 50);
        s.MaxWritesPerHour = Math.Clamp(MaxWritesPerHour, 1, 60);
        s.ChargerPauseW = ChargerPauseW <= 0 || !double.IsFinite(ChargerPauseW) ? 0 : Math.Clamp(ChargerPauseW, 5, 100);
        s.AutoRearmIdleMin = AutoRearmIdleMin <= 0 ? 0 : Math.Clamp(AutoRearmIdleMin, 2, 120);
        s.AutoRearmBusyMin = AutoRearmBusyMin <= 0 ? 0 : Math.Clamp(AutoRearmBusyMin, 5, 240);
        s.KeepLogDays = KeepLogDays <= 0 ? 0 : Math.Clamp(KeepLogDays, 3, 3650);
        // Writes need both the explicit approval and dry-run off; without approval dry-run is forced on.
        if (!s.ExperimentalApproved) s.DryRun = true;
        return s;
    }

    /// <summary>
    /// Spacing actually used between writes: the minimum interval, or the hourly cap spread evenly (3600 / cap s), whichever
    /// is longer. On a long load the N1X budget declines again ~85 s after each re-send; at that cadence a 30/h cap would be
    /// used up in ~40 min and the floor would then sink back to ~40 W. Even spacing keeps every hour's floor the same.
    /// </summary>
    public int PacedIntervalSec => Math.Max(MinIntervalSec, (int)Math.Ceiling(3600.0 / Math.Max(1, MaxWritesPerHour)));

    /// <summary>The controller may really write (not just log) right now.</summary>
    public bool WritesEnabled => Mode == SustainedMode.Experimental && ExperimentalApproved && !DryRun;
}
