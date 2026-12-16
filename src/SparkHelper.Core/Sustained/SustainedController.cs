using SparkHelper.Core.Platform;

namespace SparkHelper.Core.Sustained;

public enum ControllerState
{
    /// <summary>Emergency-stopped: records telemetry, never acts until started again.</summary>
    Disabled,
    /// <summary>Recording and classifying; not allowed to act (mode, guard or revalidation).</summary>
    Monitoring,
    /// <summary>All guards pass; waiting for the decline signature.</summary>
    Armed,
    /// <summary>A profile re-send was requested; waiting for it and then verifying the recovery in telemetry.</summary>
    Recovering,
    /// <summary>Minimum interval between writes.</summary>
    Cooldown,
    /// <summary>SoC at/above the suspend temperature: no writes until it stays below the resume temperature.</summary>
    ThermalHold,
    /// <summary>Repeated failures or unexpected firmware behaviour: no writes until the user acknowledges.</summary>
    Fault,
}

public sealed record ControllerEvent(DateTime Time, string Kind, string Message);

public sealed record ReassertTicket(bool Accepted, string Message, DateTime At, string Id = "");
public sealed record ReassertOutcome(bool Ok, string Message, DateTime At);

/// <summary>Reasserts the active thermal preset through the selected OEM provider. Implementations must be rate-limited too.</summary>
public interface IProfileReasserter
{
    ReassertTicket Start(string providerId, string reason, DateTime now);
    /// <summary>Null while the write is pending.</summary>
    ReassertOutcome? Poll(ReassertTicket ticket, DateTime now);
}

/// <summary>
/// Guarded controller for provider-detected power-policy declines. It acts only in <see cref="SustainedMode.Experimental"/>
/// on validated hardware, on AC, with fresh SoC temperature telemetry below the guard, after the decline signature held
/// for <see cref="SustainedSettings.TriggerHoldSec"/>, at most once per <see cref="SustainedSettings.MinIntervalSec"/> and
/// <see cref="SustainedSettings.MaxWritesPerHour"/>; every write is verified in telemetry, and repeated failures fault.
/// The goal is to keep the eligible budget, not to force power: a steady GPU in normal power sharing is never touched.
/// Time comes from the samples, so the logic is deterministic and testable.
/// </summary>
public sealed class SustainedController
{
    readonly IProfileReasserter _reasserter;
    readonly Func<SustainedSettings> _settings;
    readonly Func<SustainedSupport> _support;
    readonly Func<uint?> _capMhz;
    readonly Func<ThermalPresetSelection?> _preset;
    readonly List<SustainedSample> _history = new();
    readonly List<ControllerEvent> _events = new();
    readonly List<DateTime> _writes = new();

    public static readonly TimeSpan HistoryLength = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan ClassifyWindow = TimeSpan.FromSeconds(120);
    /// <summary>Samples since the last write (at most this far back) that decline detection compares against.</summary>
    public static readonly TimeSpan DeclineWindow = TimeSpan.FromMinutes(5);
    /// <summary>
    /// The optional charger pause (<see cref="SustainedSettings.ChargerPauseW"/>, off by default). A re-send raises the
    /// GPU budget by 30–40 W within seconds, and the charge current does not back off that fast: on 2026-11-27 the
    /// charger was feeding the pack at 15–35 W when a re-send took the GPU from 25 to 60 W, and it cut out within 20 s.
    /// With the pause on, no writes while the pack charges at the chosen rate or more, or while it loses charge on AC
    /// (the charger is already maxed out); the hold lasts <see cref="ChargerBusyHold"/> after the last such sample.
    /// It is off by default since 0.3.2: under GPU load a 100 W charger is at its limit most of the time, so the pause
    /// kept re-sends from ever happening when they were wanted, and cut-outs also came without any re-send. A charger
    /// that really cuts out is still caught afterwards (<see cref="ChargerHold"/>). This is the rate the pause used by
    /// default before, and a sensible one to start from when turning it on.
    /// </summary>
    public const double ChargerBusyW = 10;
    /// <summary>A battery-energy drop faster than this is a gauge re-sync, not a discharge rate (the laptop peaks near 120 W).</summary>
    public const double GaugeStepW = 150;
    public static readonly TimeSpan ChargerBusyHold = TimeSpan.FromMinutes(3);
    /// <summary>
    /// The charger cutting out under load means the total draw is past what it can deliver; a re-send raises the GPU
    /// budget and makes it worse. Measured 2026-11-27 (game, 60 % battery): after a recovered re-send took the GPU to
    /// 60 W, Windows logged eight AC/battery switches in 100 s (2–8 s each, the screen flashing at every one); with
    /// re-sends paused the GPU settled at 33–37 W and the charger held. Two drops within <see cref="ChargerDropWindow"/>,
    /// or one within <see cref="ChargerDropAfterWrite"/> of a write, stop writes for <see cref="ChargerHold"/>.
    /// </summary>
    public static readonly TimeSpan ChargerDropWindow = TimeSpan.FromMinutes(5), ChargerDropAfterWrite = TimeSpan.FromSeconds(90),
        ChargerHold = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan RevalidateAfterResume = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan HelperTimeout = TimeSpan.FromSeconds(60);

    public ControllerState State { get; private set; } = ControllerState.Monitoring;
    public string StateReason { get; private set; } = "starting";
    public Classification? LastClassification { get; private set; }
    public int Attempts { get; private set; }
    public int Successes { get; private set; }
    public int ConsecutiveFailures { get; private set; }
    public int TotalFailures { get; private set; }
    public int DryRunDecisions { get; private set; }
    public ControllerEvent? LastRecovery { get; private set; }
    public bool TempWarning { get; private set; }
    public IReadOnlyList<SustainedSample> History => _history;
    public IReadOnlyList<ControllerEvent> Events => _events;
    public event Action<ControllerEvent>? EventRaised;

    bool _stopped, _batteryHot;
    readonly List<DateTime> _acDrops = [];
    bool? _lastAc;
    DateTime? _chargerHoldUntil, _chargerBusyUntil, _lastTempWarning;
    double _chargerPauseSeen;
    string? _chargerBusyWhy, _chargerBusyResume;
    public int ChargerDrops { get; private set; }
    /// <summary>Every failure of the current run was a verified non-recovery (not a write error or a helper timeout).</summary>
    bool _onlyNoRecovery = true;
    /// <summary>A re-send verifiably recovered power during the current load; <see cref="_keepAliveWrite"/>: the write in flight is one.</summary>
    bool _keepAliveArmed, _keepAliveWrite;
    static readonly TimeSpan KeepAliveIdle = TimeSpan.FromSeconds(30);
    DateTime? _signatureSince, _coolBelowSince, _revalidateUntil, _lastWrite, _verifyFrom, _idleSince, _lastBusy, _faultSince;
    public int AutoRearms { get; private set; }
    /// <summary>Busy re-arms since the last verified recovery: each one doubles the wait before the next (capped at ×8).</summary>
    int _busyRearms;
    /// <summary>The GPU counts as idle for auto re-arm below this utilisation.</summary>
    const uint IdleUtilPct = 20;
    ReassertTicket? _ticket;
    IReadOnlyList<SustainedSample> _before = [];
    ISustainedProvider? _lastProvider;
    /// <summary>Reference returned by the provider after its last verified recovery.</summary>
    double? _reference;
    string? _dropReason;

    public SustainedController(IProfileReasserter reasserter, Func<SustainedSettings> settings, Func<SustainedSupport> support,
                               Func<uint?>? capMhz = null, Func<ThermalPresetSelection?>? preset = null)
    {
        _reasserter = reasserter; _settings = settings; _support = support;
        _capMhz = capMhz ?? (() => null); _preset = preset ?? (() => null);
    }

    /// <summary>Feed every telemetry sample (about every <see cref="SustainedSettings.SampleSec"/> seconds).</summary>
    public void Observe(SustainedSample s)
    {
        var now = s.Time;
        var prev = _history.Count > 0 ? _history[^1] : null;
        _history.Add(s);
        _history.RemoveAll(x => now - x.Time > HistoryLength);
        var support = _support();
        var provider = support.Provider;
        if (_lastProvider != provider)
        {
            if (_lastProvider is not null)
            {
                Revalidate(now, "Sustained provider changed.");
                _history.Clear();
                _history.Add(s);
            }
            _lastProvider = provider;
            _signatureSince = null;
            _reference = null;
            _keepAliveArmed = false;
        }
        var cfg = _settings().ForProvider(provider?.Id);
        var preset = _preset();
        // Only samples after the last decision count: the pre-write limit must not re-trigger once the platform recovered.
        var window = _history.Where(x => now - x.Time <= ClassifyWindow && (_lastWrite is not DateTime lw0 || x.Time > lw0)).ToList();
        LastClassification = support.Classify(window, _capMhz(), preset);

        TrackTemperature(s, cfg);
        TrackLoad(s);
        TrackCharger(s, cfg.ChargerPauseW);
        if (State == ControllerState.Recovering) { StepRecovering(s, cfg, provider!); return; }   // a write in flight is always seen through
        if (_stopped) { Set(ControllerState.Disabled, "emergency stop: telemetry only"); return; }
        if (State == ControllerState.Fault) { TryAutoRearm(s, cfg); return; }

        // A gap in telemetry (sleep, hung sensor) means everything has to be revalidated.
        if (prev is not null && now - prev.Time > TimeSpan.FromSeconds(cfg.SampleSec * 3 + 2))
            _revalidateUntil = now + TimeSpan.FromSeconds(Math.Max(30, cfg.SampleSec * 5));

        if (Blocked(s, cfg, now, support, preset) is string why) { _signatureSince = null; Set(why.StartsWith("thermal") ? ControllerState.ThermalHold : ControllerState.Monitoring, why); return; }
        if (_lastWrite is DateTime lw && now - lw < TimeSpan.FromSeconds(cfg.PacedIntervalSec))
        { Set(ControllerState.Cooldown, $"next write allowed in {(lw + TimeSpan.FromSeconds(cfg.PacedIntervalSec) - now).TotalSeconds:0} s"); TrackSignature(now, window, provider!); return; }

        Set(ControllerState.Armed, _keepAliveArmed && cfg.KeepAlive ? "keeping the budget up while the GPU is loaded" : "watching for the power-policy decline");
        bool declining = TrackSignature(now, window, provider!) && now - _signatureSince!.Value >= TimeSpan.FromSeconds(cfg.TriggerHoldSec);
        bool keepAlive = !declining && KeepAliveDue(now, cfg);
        if (!declining && !keepAlive) return;

        _writes.RemoveAll(w => now - w > TimeSpan.FromHours(1));
        if (_writes.Count >= cfg.MaxWritesPerHour) { Set(ControllerState.Cooldown, $"hourly write limit ({cfg.MaxWritesPerHour}) reached"); return; }

        string reason = keepAlive
            ? $"keep-alive: GPU loaded for the {(now - _lastWrite!.Value).TotalSeconds:0} s since the last re-send (the budget declines again ~20 s after each one)"
            : _dropReason ?? LastClassification!.Explanation;
        _keepAliveWrite = keepAlive;
        _before = window.Where(x => now - x.Time <= TimeSpan.FromSeconds(10)).ToArray();
        _lastWrite = now; _writes.Add(now); _signatureSince = null;

        if (!cfg.WritesEnabled)
        {
            DryRunDecisions++;
            Raise(now, "dry-run", $"Would re-send the {provider!.Id} thermal preset now: {reason}");
            Set(ControllerState.Cooldown, "dry run: decision logged, nothing written");
            return;
        }
        Attempts++;
        _ticket = _reasserter.Start(provider!.Id, reason, now);
        if (!_ticket.Accepted) { Fail(now, cfg, $"re-send not started: {_ticket.Message}"); return; }
        Raise(now, "write", $"Re-sending the {provider.Id} thermal preset ({_ticket.Message}): {reason}");
        Set(ControllerState.Recovering, "waiting for the tuning helper");
    }

    string? Blocked(SustainedSample s, SustainedSettings cfg, DateTime now, SustainedSupport support, ThermalPresetSelection? preset)
    {
        if (cfg.Mode != SustainedMode.Experimental) return $"mode {cfg.Mode}: no automatic writes";
        if (!support.Available) return support.Compatibility.Reason;
        if (support.Provider!.Refusal(preset) is string refusal) return refusal;
        if (s.OnAc is null) return "AC status unknown: no writes";
        if (s.OnAc == false) return "on battery: no writes";
        if (s.SocTempC is not double soc || !double.IsFinite(soc) || soc <= 0) return "SoC temperature unavailable: no writes";
        if (State == ControllerState.ThermalHold || s.SocTempC >= cfg.SuspendC)
        {
            if (s.SocTempC >= cfg.SuspendC) _coolBelowSince = null;
            else if (s.SocTempC < cfg.ResumeC) _coolBelowSince ??= now;
            else _coolBelowSince = null;
            if (_coolBelowSince is not DateTime since || now - since < TimeSpan.FromSeconds(cfg.ResumeHoldSec))
                return $"thermal hold: SoC {s.SocTempC:0} °C (writes resume after {cfg.ResumeHoldSec} s below {cfg.ResumeC:0} °C)";
            _coolBelowSince = null;
        }
        if (s.BatteryTempC is double bat)
        {
            if (bat >= cfg.BatteryMaxC) _batteryHot = true;
            else if (bat < cfg.BatteryMaxC - 3) _batteryHot = false;
            if (_batteryHot) return $"thermal hold (battery): {bat:0} °C (writes resume below {cfg.BatteryMaxC - 3:0} °C)";
        }
        if (_chargerHoldUntil is DateTime hold && now < hold)
            return $"charger unstable: it cut out under load, so no re-sends until {hold:HH:mm} (a re-send raises the draw further). " +
                   "Use the original charger and cable directly on the laptop.";
        if (_chargerBusyUntil is DateTime busy && now < busy)
            return $"charger at its limit: {_chargerBusyWhy}. Automatic re-sends wait, because a re-send raises GPU power " +
                   "by 30 to 40 W and the charger cut out under that before. They resume by themselves 3 minutes after the " +
                   $"charger has power to spare{_chargerBusyResume}. The profile stays active." +
                   (_chargerBusyResume is { Length: > 0 } ? "" : " `spark sustained guard --charger 0` turns this pause off.");
        if (_revalidateUntil is DateTime until && now < until) return $"revalidating telemetry ({(until - now).TotalSeconds:0} s)";
        _revalidateUntil = null;
        return null;
    }

    /// <param name="pauseW">
    /// The charger pause: charging at this many watts or more, or losing charge on AC, pauses re-sends. 0 = no such
    /// pause; only a charger that actually cut out holds them.
    /// </param>
    void TrackCharger(SustainedSample s, double pauseW)
    {
        var now = s.Time;
        if (pauseW <= 0) { _chargerBusyUntil = null; _chargerPauseSeen = pauseW; }
        else if (s.OnAc == true)
        {
            string? why = null;
            string resume = "";
            if (s.BatteryChargeW is double chg && chg >= pauseW)
            {
                why = $"the battery is taking {chg:0} W of the charger's output";
                resume = $" (charging below {pauseW:0} W" + (pauseW <= 15 ? ", usually above 95 % charge)" : ")") +
                         ". `spark sustained guard --charger W` changes that limit, 0 turns it off";
            }
            else if (s.BatteryDischargeW is double dis && dis >= 1)
                why = $"the battery is supplying {dis:0} W on AC: the charger is maxed out";
            else if (s.BatteryMwh is double mwh && _history.FirstOrDefault(x => now - x.Time <= TimeSpan.FromSeconds(90) && x.BatteryMwh is not null) is { BatteryMwh: double then } first
                     && then - mwh >= 150 && now - first.Time >= TimeSpan.FromSeconds(30))
            {
                // mWh over seconds → watts. More than the laptop can draw means the gauge re-synced in one step: it holds
                // its "full" reading until the pack is ~5 % down (2026-12-09: 77,734 → 73,444 mWh between two samples).
                double sec = (now - first.Time).TotalSeconds, watts = (then - mwh) * 3.6 / sec;
                why = watts > GaugeStepW
                    ? $"the battery gauge dropped {then - mwh:0} mWh in one step on AC (it had held its full reading while the pack discharged): the charger is maxed out"
                    : $"the battery lost {then - mwh:0} mWh in {sec:0} s on AC: the charger is maxed out";
            }
            if (why is not null) { _chargerBusyUntil = now + ChargerBusyHold; _chargerBusyWhy = why; _chargerBusyResume = resume; _keepAliveArmed = false; }
            // Raising the limit past the present rate ends a pause that only charging had caused.
            else if (_chargerBusyResume is { Length: > 0 } && s.BatteryChargeW is double now2 && now2 < pauseW && pauseW != _chargerPauseSeen)
                _chargerBusyUntil = null;
            _chargerPauseSeen = pauseW;
        }
        if (_lastAc == true && s.OnAc == false)
        {
            ChargerDrops++;
            _acDrops.Add(now);
            _acDrops.RemoveAll(t => now - t > ChargerDropWindow);
            bool afterWrite = _lastWrite is DateTime lw && now - lw <= ChargerDropAfterWrite;
            if ((_acDrops.Count >= 2 || afterWrite) && (_chargerHoldUntil is not DateTime h || now >= h))
            {
                _chargerHoldUntil = now + ChargerHold;
                _keepAliveArmed = false;
                Raise(now, "warning", $"Charger cut out {_acDrops.Count}× in {ChargerDropWindow.TotalMinutes:0} min" +
                    (afterWrite ? $", {(now - _lastWrite!.Value).TotalSeconds:0} s after a re-send" : "") +
                    $": the load is more than it can deliver. No re-sends until {_chargerHoldUntil:HH:mm}.");
            }
            else if (_chargerHoldUntil is DateTime h2 && now < h2) _chargerHoldUntil = now + ChargerHold;   // still dropping: extend
        }
        if (s.OnAc is bool ac) _lastAc = ac;
    }

    bool TrackSignature(DateTime now, IReadOnlyList<SustainedSample> window, ISustainedProvider provider)
    {
        // Decline detection looks further back than classification: with only 2 min, a slow decline drags its own
        // plateau reference down with it (measured 52.6 → 50.4 W before the trigger fired).
        var since = _history.Where(x => now - x.Time <= DeclineWindow && (_lastWrite is not DateTime lw || x.Time > lw)).ToList();
        _dropReason = window.Count == 0 || since.Count == 0 ? null : provider.DetectDecline(since, LastClassification!, _lastWrite, _reference);
        if (_dropReason is null) { _signatureSince = null; return false; }
        _signatureSince ??= now;
        return true;
    }

    void StepRecovering(SustainedSample s, SustainedSettings cfg, ISustainedProvider provider)
    {
        var now = s.Time;
        if (_verifyFrom is null)
        {
            var outcome = _reasserter.Poll(_ticket!, now);
            if (outcome is null)
            {
                if (now - _ticket!.At > HelperTimeout) Fail(now, cfg, "tuning helper did not report a result within 60 s");
                return;
            }
            if (!outcome.Ok && outcome.Message.StartsWith("refused:"))
            {
                // The elevated side's own guard said no (battery hot or unreadable, not on AC, ...): not a firmware failure.
                _ticket = null;
                Raise(now, "refused", $"Re-send refused by the tuning helper: {outcome.Message["refused:".Length..].Trim()}");
                Set(ControllerState.Cooldown, "re-send refused by a guard");
                return;
            }
            if (!outcome.Ok) { Fail(now, cfg, $"firmware write failed: {outcome.Message}"); return; }
            _verifyFrom = outcome.At;
            Set(ControllerState.Recovering, $"written at {outcome.At:HH:mm:ss}; verifying for {cfg.VerifySec} s");
            return;
        }
        if (now - _verifyFrom.Value < TimeSpan.FromSeconds(cfg.VerifySec)) return;

        var after = _history.Where(x => x.Time >= _verifyFrom.Value).ToList();
        var verdict = provider.Verify(_before, after, _reference);
        _verifyFrom = null; _ticket = null;
        if (verdict.Recovered is null && verdict.NothingToRecover)
        {
            // The GPU was not limited: the write held power. Not a failure, and not a recovery either.
            Raise(now, "held", verdict.Message);
            Set(ControllerState.Cooldown, _keepAliveWrite ? "keep-alive re-send; minimum interval before the next write"
                                                          : "nothing to recover; minimum interval before the next write");
        }
        else if (verdict.Recovered is null)
        {
            Raise(now, "inconclusive", verdict.Message);
            Set(ControllerState.Cooldown, "verification inconclusive");
        }
        else if (verdict.Recovered.Value)
        {
            Successes++; ResetFailures(); _busyRearms = 0; _reference = verdict.Reference; _keepAliveArmed = true;
            LastRecovery = Raise(now, "recovered", verdict.Message);
            Set(ControllerState.Cooldown, "recovered; minimum interval before the next write");
        }
        else if (_keepAliveWrite)
        {
            // Sent before any decline: nothing to recover, so no change is not a failure.
            Raise(now, "held", verdict.Message.Replace("no recovery", "held"));
            Set(ControllerState.Cooldown, "keep-alive re-send; minimum interval before the next write");
        }
        else Fail(now, cfg, verdict.Message, noRecovery: true);
        _keepAliveWrite = false;
    }

    /// <summary>
    /// Keep-alive is due once a re-send verifiably recovered power in this load, the paced interval has passed (checked by
    /// the caller), and the GPU stayed loaded since the last write (≥ 60 % busy samples at real power, busy now: prompt
    /// reads with ~3 s gaps count as loaded). Thermal, configured-cap and Cool/Quiet limits stop it.
    /// </summary>
    bool KeepAliveDue(DateTime now, SustainedSettings cfg)
    {
        if (!cfg.KeepAlive || !_keepAliveArmed || _lastWrite is not DateTime lw) return false;
        if (LastClassification?.Kind is Bottleneck.Thermal or Bottleneck.ConfiguredCap or Bottleneck.OemQuietMode) return false;
        var since = _history.Where(x => x.Time > lw).ToList();
        if (since.Count < 5 || !since[^1].Busy) return false;
        var busy = since.Where(x => x.Busy && x.GpuW is not null).ToList();
        return busy.Count >= since.Count * 0.6 && busy.Average(x => x.GpuW!.Value) >= 20;
    }

    /// <summary>The load ended (30 s without a busy sample): the next keep-alive needs a new verified recovery.</summary>
    void TrackLoad(SustainedSample s)
    {
        if (s.Busy) _lastBusy = s.Time;
        else if (_lastBusy is not DateTime b || s.Time - b > KeepAliveIdle) _keepAliveArmed = false;
    }

    /// <summary>
    /// In a fault caused only by re-sends that did not recover power, re-arm once the GPU has been idle for
    /// <see cref="SustainedSettings.AutoRearmIdleMin"/>. On the N1X the deeper ~17 W floor seen after a crash and charger
    /// dropouts ignored re-sends and cleared only after the GPU sat idle; without this the controller stayed faulted for
    /// days and every later decline went uncorrected. A write error or an unresponsive helper still waits for the user.
    /// </summary>
    void TryAutoRearm(SustainedSample s, SustainedSettings cfg)
    {
        if (!_onlyNoRecovery) return;
        // A load that never pauses: re-arm on a timer instead, with a doubling wait so a floor re-sends cannot lift
        // costs at most three writes per wait.
        if (cfg.AutoRearmBusyMin > 0 && _faultSince is DateTime since)
        {
            int wait = cfg.AutoRearmBusyMin << Math.Min(_busyRearms, 3);
            if (s.Time - since >= TimeSpan.FromMinutes(wait) && (s.GpuUtil is not uint u || u >= IdleUtilPct))
            {
                _busyRearms++;
                Rearm(s, $"GPU still loaded {wait} min after the fault: re-armed to try again " +
                         $"(next wait {cfg.AutoRearmBusyMin << Math.Min(_busyRearms, 3)} min if it faults again).");
                return;
            }
        }
        if (cfg.AutoRearmIdleMin <= 0) return;
        if (s.GpuUtil is not uint util || util >= IdleUtilPct) { _idleSince = null; return; }
        _idleSince ??= s.Time;
        if (s.Time - _idleSince.Value < TimeSpan.FromMinutes(cfg.AutoRearmIdleMin)) return;
        Rearm(s, $"GPU idle for {cfg.AutoRearmIdleMin} min after the fault: re-armed automatically.");
    }

    void Rearm(SustainedSample s, string message)
    {
        AutoRearms++;
        Raise(s.Time, "rearm", message);
        ResetFailures();
        _reference = null; _signatureSince = null;
        _revalidateUntil = s.Time + TimeSpan.FromSeconds(30);
        Set(ControllerState.Monitoring, "re-armed automatically after the fault");
    }

    void ResetFailures() { ConsecutiveFailures = 0; _onlyNoRecovery = true; _idleSince = null; _faultSince = null; }

    void Fail(DateTime now, SustainedSettings cfg, string message, bool noRecovery = false)
    {
        _ticket = null; _verifyFrom = null; _keepAliveArmed = false; _keepAliveWrite = false;
        ConsecutiveFailures++; TotalFailures++;
        _onlyNoRecovery &= noRecovery;
        LastRecovery = Raise(now, "failed", message);
        _reference = null;
        if (ConsecutiveFailures >= cfg.MaxFailures)
        {
            _faultSince = now;
            Raise(now, "fault", $"{ConsecutiveFailures} consecutive failures: automatic writes stopped until acknowledged.");
            Set(ControllerState.Fault, $"{ConsecutiveFailures} consecutive failures; acknowledge to re-arm");
        }
        else Set(ControllerState.Cooldown, message);
    }

    /// <summary>Minutes between two logged temperature warnings. A CPU load swings the SoC by 5 °C within seconds, so the
    /// 3 °C hysteresis alone logged a new episode every 20 s: 141 of the 282 events on 2026-12-09.</summary>
    public const double WarnRepeatMin = 10;

    /// <summary>Warns once per episode; the episode ends only 3 °C below the warning level (no repeats while hovering),
    /// and a new episode is logged at most once per <see cref="WarnRepeatMin"/>. <see cref="TempWarning"/> stays live.</summary>
    void TrackTemperature(SustainedSample s, SustainedSettings cfg)
    {
        if (s.SocTempC >= cfg.WarnC && !TempWarning)
        {
            TempWarning = true;
            if (_lastTempWarning is DateTime last && (s.Time - last).TotalMinutes < WarnRepeatMin) return;
            _lastTempWarning = s.Time;
            Raise(s.Time, "warning", $"SoC {s.SocTempC:0} °C ≥ {cfg.WarnC:0} °C warning level.");
        }
        else if (TempWarning && (s.SocTempC is null || s.SocTempC < cfg.WarnC - 3)) TempWarning = false;
    }

    /// <summary>Stops all automatic writes immediately (a write already sent is still verified and logged).</summary>
    public void EmergencyStop(DateTime now)
    {
        _stopped = true; _signatureSince = null; _keepAliveArmed = false;
        Raise(now, "stop", "Emergency stop: automatic writes disabled.");
        if (State != ControllerState.Recovering) Set(ControllerState.Disabled, "emergency stop: telemetry only");
    }

    /// <summary>Re-enables the controller after an emergency stop or a fault; guards are revalidated first.</summary>
    public void Start(DateTime now)
    {
        bool was = _stopped || State == ControllerState.Fault;
        _stopped = false;
        if (State == ControllerState.Fault) { ResetFailures(); Set(ControllerState.Monitoring, "fault acknowledged"); }
        else if (State == ControllerState.Disabled) Set(ControllerState.Monitoring, "started");
        if (was) { _revalidateUntil = now + TimeSpan.FromSeconds(30); Raise(now, "start", "Controller started; revalidating telemetry."); }
    }

    public void Acknowledge(DateTime now) => Start(now);

    /// <summary>System resumed from sleep: in-flight state is dropped and telemetry is revalidated before any write.</summary>
    public void OnResume(DateTime now) => Revalidate(now, "System resumed.");

    void Revalidate(DateTime now, string reason)
    {
        if (State == ControllerState.Recovering) { _ticket = null; _verifyFrom = null; Raise(now, "inconclusive", reason + " Recovery verification interrupted."); }
        _signatureSince = null; _reference = null; _keepAliveArmed = false; _revalidateUntil = now + RevalidateAfterResume;
        if (State is ControllerState.Recovering or ControllerState.Armed or ControllerState.Cooldown) Set(ControllerState.Monitoring, "revalidating telemetry");
        Raise(now, "resume", reason + " Revalidating for 60 s before any write.");
    }

    void Set(ControllerState st, string reason)
    {
        if (st != State) Raise(_history.Count > 0 ? _history[^1].Time : DateTime.Now, "state", $"{State} → {st}: {reason}");
        State = st; StateReason = reason;
    }

    ControllerEvent Raise(DateTime t, string kind, string msg)
    {
        var e = new ControllerEvent(t, kind, msg);
        _events.Add(e);
        if (_events.Count > 500) _events.RemoveRange(0, _events.Count - 500);
        EventRaised?.Invoke(e);
        return e;
    }
}
