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
    /// <summary>Every failure of the current run was a verified non-recovery (not a write error or a helper timeout).</summary>
    bool _onlyNoRecovery = true;
    DateTime? _signatureSince, _coolBelowSince, _revalidateUntil, _lastWrite, _verifyFrom, _idleSince;
    public int AutoRearms { get; private set; }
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
        }
        var cfg = _settings().ForProvider(provider?.Id);
        var preset = _preset();
        // Only samples after the last decision count: the pre-write limit must not re-trigger once the platform recovered.
        var window = _history.Where(x => now - x.Time <= ClassifyWindow && (_lastWrite is not DateTime lw0 || x.Time > lw0)).ToList();
        LastClassification = support.Classify(window, _capMhz(), preset);

        TrackTemperature(s, cfg);
        if (State == ControllerState.Recovering) { StepRecovering(s, cfg, provider!); return; }   // a write in flight is always seen through
        if (_stopped) { Set(ControllerState.Disabled, "emergency stop: telemetry only"); return; }
        if (State == ControllerState.Fault) { TryAutoRearm(s, cfg); return; }

        // A gap in telemetry (sleep, hung sensor) means everything has to be revalidated.
        if (prev is not null && now - prev.Time > TimeSpan.FromSeconds(cfg.SampleSec * 3 + 2))
            _revalidateUntil = now + TimeSpan.FromSeconds(Math.Max(30, cfg.SampleSec * 5));

        if (Blocked(s, cfg, now, support, preset) is string why) { _signatureSince = null; Set(why.StartsWith("thermal") ? ControllerState.ThermalHold : ControllerState.Monitoring, why); return; }
        if (_lastWrite is DateTime lw && now - lw < TimeSpan.FromSeconds(cfg.PacedIntervalSec))
        { Set(ControllerState.Cooldown, $"next write allowed in {(lw + TimeSpan.FromSeconds(cfg.PacedIntervalSec) - now).TotalSeconds:0} s"); TrackSignature(now, window, provider!); return; }

        Set(ControllerState.Armed, "watching for the power-policy decline");
        if (!TrackSignature(now, window, provider!) || now - _signatureSince!.Value < TimeSpan.FromSeconds(cfg.TriggerHoldSec)) return;

        _writes.RemoveAll(w => now - w > TimeSpan.FromHours(1));
        if (_writes.Count >= cfg.MaxWritesPerHour) { Set(ControllerState.Cooldown, $"hourly write limit ({cfg.MaxWritesPerHour}) reached"); return; }

        string reason = _dropReason ?? LastClassification!.Explanation;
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
        if (_revalidateUntil is DateTime until && now < until) return $"revalidating telemetry ({(until - now).TotalSeconds:0} s)";
        _revalidateUntil = null;
        return null;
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
        if (verdict.Recovered is null)
        {
            Raise(now, "inconclusive", verdict.Message);
            Set(ControllerState.Cooldown, "verification inconclusive");
        }
        else if (verdict.Recovered.Value)
        {
            Successes++; ResetFailures(); _reference = verdict.Reference;
            LastRecovery = Raise(now, "recovered", verdict.Message);
            Set(ControllerState.Cooldown, "recovered; minimum interval before the next write");
        }
        else Fail(now, cfg, verdict.Message, noRecovery: true);
    }

    /// <summary>
    /// In a fault caused only by re-sends that did not recover power, re-arm once the GPU has been idle for
    /// <see cref="SustainedSettings.AutoRearmIdleMin"/>. On the N1X the deeper ~17 W floor seen after a crash and charger
    /// dropouts ignored re-sends and cleared only after the GPU sat idle; without this the controller stayed faulted for
    /// days and every later decline went uncorrected. A write error or an unresponsive helper still waits for the user.
    /// </summary>
    void TryAutoRearm(SustainedSample s, SustainedSettings cfg)
    {
        if (cfg.AutoRearmIdleMin <= 0 || !_onlyNoRecovery) return;
        if (s.GpuUtil is not uint util || util >= IdleUtilPct) { _idleSince = null; return; }
        _idleSince ??= s.Time;
        if (s.Time - _idleSince.Value < TimeSpan.FromMinutes(cfg.AutoRearmIdleMin)) return;
        AutoRearms++;
        Raise(s.Time, "rearm", $"GPU idle for {cfg.AutoRearmIdleMin} min after the fault: re-armed automatically.");
        ResetFailures();
        _reference = null; _signatureSince = null;
        _revalidateUntil = s.Time + TimeSpan.FromSeconds(30);
        Set(ControllerState.Monitoring, "re-armed after the GPU was idle");
    }

    void ResetFailures() { ConsecutiveFailures = 0; _onlyNoRecovery = true; _idleSince = null; }

    void Fail(DateTime now, SustainedSettings cfg, string message, bool noRecovery = false)
    {
        _ticket = null; _verifyFrom = null;
        ConsecutiveFailures++; TotalFailures++;
        _onlyNoRecovery &= noRecovery;
        LastRecovery = Raise(now, "failed", message);
        _reference = null;
        if (ConsecutiveFailures >= cfg.MaxFailures)
        {
            Raise(now, "fault", $"{ConsecutiveFailures} consecutive failures: automatic writes stopped until acknowledged.");
            Set(ControllerState.Fault, $"{ConsecutiveFailures} consecutive failures; acknowledge to re-arm");
        }
        else Set(ControllerState.Cooldown, message);
    }

    /// <summary>Warns once per episode; the episode ends only 3 °C below the warning level (no repeats while hovering).</summary>
    void TrackTemperature(SustainedSample s, SustainedSettings cfg)
    {
        if (s.SocTempC >= cfg.WarnC && !TempWarning) { TempWarning = true; Raise(s.Time, "warning", $"SoC {s.SocTempC:0} °C ≥ {cfg.WarnC:0} °C warning level."); }
        else if (TempWarning && (s.SocTempC is null || s.SocTempC < cfg.WarnC - 3)) TempWarning = false;
    }

    /// <summary>Stops all automatic writes immediately (a write already sent is still verified and logged).</summary>
    public void EmergencyStop(DateTime now)
    {
        _stopped = true; _signatureSince = null;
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
        _signatureSince = null; _reference = null; _revalidateUntil = now + RevalidateAfterResume;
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
