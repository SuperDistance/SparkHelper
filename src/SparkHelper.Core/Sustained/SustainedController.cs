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

/// <summary>Re-sends the active HP thermal profile (WMI 0x4C → \_SB.WMID.STPS). Implementations must be rate-limited too.</summary>
public interface IProfileReasserter
{
    ReassertTicket Start(string reason, DateTime now);
    /// <summary>Null while the write is pending.</summary>
    ReassertOutcome? Poll(ReassertTicket ticket, DateTime now);
}

/// <summary>
/// Guarded controller for the HP N1X platform power-policy decline. It acts only in <see cref="SustainedMode.Experimental"/>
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
    readonly Func<Compatibility> _compat;
    readonly Func<uint?> _capMhz;
    readonly Func<FirmwareThermal?> _fanMode;
    readonly List<SustainedSample> _history = new();
    readonly List<ControllerEvent> _events = new();
    readonly List<DateTime> _writes = new();

    public static readonly TimeSpan HistoryLength = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan ClassifyWindow = TimeSpan.FromSeconds(120);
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
    DateTime? _signatureSince, _coolBelowSince, _revalidateUntil, _lastWrite, _verifyFrom;
    ReassertTicket? _ticket;
    double _preGpuW, _preReliability;
    /// <summary>GPU power reached after the last verified recovery: the "full budget" reference for early detection.</summary>
    double? _refGpuW;
    string? _dropReason;

    /// <summary>Early signature: GPU still power-capped and busy, not heating, but ≥10 % below the post-recovery power.</summary>
    public const double BudgetDropFraction = 0.10;

    public SustainedController(IProfileReasserter reasserter, Func<SustainedSettings> settings, Func<Compatibility> compat,
                               Func<uint?>? capMhz = null, Func<FirmwareThermal?>? fanMode = null)
    {
        _reasserter = reasserter; _settings = settings; _compat = compat;
        _capMhz = capMhz ?? (() => null); _fanMode = fanMode ?? (() => null);
    }

    /// <summary>Feed every telemetry sample (about every <see cref="SustainedSettings.SampleSec"/> seconds).</summary>
    public void Observe(SustainedSample s)
    {
        var now = s.Time;
        var prev = _history.Count > 0 ? _history[^1] : null;
        _history.Add(s);
        _history.RemoveAll(x => now - x.Time > HistoryLength);
        var cfg = _settings().Normalized();
        // Only samples after the last decision count: the pre-write limit must not re-trigger once the platform recovered.
        var window = _history.Where(x => now - x.Time <= ClassifyWindow && (_lastWrite is not DateTime lw0 || x.Time > lw0)).ToList();
        LastClassification = ThrottleClassifier.Classify(window, _capMhz(), _fanMode());

        TrackTemperature(s, cfg);
        if (State == ControllerState.Recovering) { StepRecovering(s, cfg); return; }   // a write in flight is always seen through
        if (_stopped) { Set(ControllerState.Disabled, "emergency stop: telemetry only"); return; }
        if (State == ControllerState.Fault) return;

        // A gap in telemetry (sleep, hung sensor) means everything has to be revalidated.
        if (prev is not null && now - prev.Time > TimeSpan.FromSeconds(cfg.SampleSec * 3 + 2))
            _revalidateUntil = now + TimeSpan.FromSeconds(Math.Max(30, cfg.SampleSec * 5));

        if (Blocked(s, cfg, now) is string why) { _signatureSince = null; Set(why.StartsWith("thermal") ? ControllerState.ThermalHold : ControllerState.Monitoring, why); return; }
        if (_lastWrite is DateTime lw && now - lw < TimeSpan.FromSeconds(cfg.MinIntervalSec))
        { Set(ControllerState.Cooldown, $"next write allowed in {(lw + TimeSpan.FromSeconds(cfg.MinIntervalSec) - now).TotalSeconds:0} s"); TrackSignature(now, window); return; }

        Set(ControllerState.Armed, "watching for the power-policy decline");
        if (!TrackSignature(now, window) || now - _signatureSince!.Value < TimeSpan.FromSeconds(cfg.TriggerHoldSec)) return;

        _writes.RemoveAll(w => now - w > TimeSpan.FromHours(1));
        if (_writes.Count >= cfg.MaxWritesPerHour) { Set(ControllerState.Cooldown, $"hourly write limit ({cfg.MaxWritesPerHour}) reached"); return; }

        string reason = _dropReason ?? LastClassification!.Explanation;
        var recent = window.Where(x => now - x.Time <= TimeSpan.FromSeconds(10) && x.Busy).ToList();
        _preGpuW = recent.Where(x => x.GpuW is not null).Select(x => x.GpuW!.Value).DefaultIfEmpty().Average();
        _preReliability = recent.Count == 0 ? 0 : recent.Count(x => x.HasReason(ThrottleClassifier.Reliability)) / (double)recent.Count;
        _lastWrite = now; _writes.Add(now); _signatureSince = null;

        if (!cfg.WritesEnabled)
        {
            DryRunDecisions++;
            Raise(now, "dry-run", $"Would re-send the HP thermal profile now (GPU {_preGpuW:0} W): {reason}");
            Set(ControllerState.Cooldown, "dry run: decision logged, nothing written");
            return;
        }
        Attempts++;
        _ticket = _reasserter.Start(reason, now);
        if (!_ticket.Accepted) { Fail(now, cfg, $"re-send not started: {_ticket.Message}"); return; }
        Raise(now, "write", $"Re-sending the HP thermal profile (GPU {_preGpuW:0} W, {_ticket.Message}): {reason}");
        Set(ControllerState.Recovering, "waiting for the tuning helper");
    }

    string? Blocked(SustainedSample s, SustainedSettings cfg, DateTime now)
    {
        if (cfg.Mode != SustainedMode.Experimental) return $"mode {cfg.Mode}: no automatic writes";
        var compat = _compat();
        if (!compat.ControlAllowed) return compat.Reason;
        if (s.OnAc is null) return "AC status unknown: no writes";
        if (s.OnAc == false) return "on battery: no writes";
        if (s.SocTempC is null) return "SoC temperature unavailable: no writes";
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

    bool TrackSignature(DateTime now, IReadOnlyList<SustainedSample> window)
    {
        bool drop = BudgetDrop(now, window);   // always evaluated: it also sets the explanation
        bool sig = drop || LastClassification?.Kind is Bottleneck.PlatformLimit or Bottleneck.PolicyDecline;
        if (!sig) { _signatureSince = null; return false; }
        _signatureSince ??= now;
        return true;
    }

    /// <summary>
    /// The decline starts ~2 min after each write and runs ~0.1 W/s. The slope test needs ~60 s of decline; comparing with
    /// the power the GPU reached after the last verified recovery catches it after ~5 W. Requires the GPU to stay busy and
    /// power-capped (0x4, so a lighter workload does not count) and the SoC not to be heating up (not a thermal response).
    /// </summary>
    bool BudgetDrop(DateTime now, IReadOnlyList<SustainedSample> window)
    {
        _dropReason = null;
        if (_refGpuW is not double reference || _lastWrite is not DateTime lw || now - lw < TimeSpan.FromSeconds(45)) return false;
        if (LastClassification?.Kind is Bottleneck.Thermal or Bottleneck.ConfiguredCap or Bottleneck.OemQuietMode or Bottleneck.Idle) return false;
        var recent = window.Where(x => now - x.Time <= TimeSpan.FromSeconds(20)).ToList();
        if (recent.Count < 4 || !recent.All(x => x.Busy && x.GpuW is not null)) return false;
        if (recent.Count(x => x.HasReason(ThrottleClassifier.SwPowerCap)) < recent.Count * 0.7) return false;
        double avg = recent.Average(x => x.GpuW!.Value);
        if (avg > reference * (1 - BudgetDropFraction)) return false;
        var minute = window.Where(x => now - x.Time <= TimeSpan.FromSeconds(60)).ToList();
        if (ThrottleClassifier.Slope(minute, x => x.SocTempC) is double heat && heat > 0.02) return false;
        _dropReason = $"GPU {avg:0} W is {1 - avg / reference:P0} below the {reference:0} W reached after the last re-send, still power-capped and not heating: the platform budget is shrinking again.";
        return true;
    }

    void StepRecovering(SustainedSample s, SustainedSettings cfg)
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
        var busy = after.Where(x => x.Busy).ToList();
        _verifyFrom = null; _ticket = null;
        if (busy.Count < Math.Max(3, after.Count / 2))
        {
            Raise(now, "inconclusive", "GPU load stopped during verification; recovery not judged.");
            Set(ControllerState.Cooldown, "verification inconclusive (GPU not busy)");
            return;
        }
        var tail = busy.Skip(busy.Count / 2).ToList();
        double post = tail.Where(x => x.GpuW is not null).Select(x => x.GpuW!.Value).DefaultIfEmpty().Average();
        double rel = busy.Count(x => x.HasReason(ThrottleClassifier.Reliability)) / (double)busy.Count;
        // Recovered = clearly more power than before (+4 W, above sample noise), or back at the power the last verified
        // recovery reached (an early trigger starts only ~10 % below it), or the 0x400 limit cleared.
        bool powerUp = post >= _preGpuW + 4 || (_refGpuW is double reference && post >= reference * 0.95 && post > _preGpuW);
        bool limitCleared = _preReliability >= 0.6 && rel <= 0.2;
        if (powerUp || limitCleared)
        {
            Successes++; ConsecutiveFailures = 0; _refGpuW = post;
            LastRecovery = Raise(now, "recovered", $"Recovered: GPU {_preGpuW:0} → {post:0} W, 0x400 {_preReliability:P0} → {rel:P0}.");
            Set(ControllerState.Cooldown, "recovered; minimum interval before the next write");
        }
        else Fail(now, cfg, $"no recovery: GPU {_preGpuW:0} → {post:0} W, 0x400 {_preReliability:P0} → {rel:P0}");
    }

    void Fail(DateTime now, SustainedSettings cfg, string message)
    {
        _ticket = null; _verifyFrom = null;
        ConsecutiveFailures++; TotalFailures++;
        LastRecovery = Raise(now, "failed", message);
        _refGpuW = null;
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
        if (State == ControllerState.Fault) { ConsecutiveFailures = 0; Set(ControllerState.Monitoring, "fault acknowledged"); }
        else if (State == ControllerState.Disabled) Set(ControllerState.Monitoring, "started");
        if (was) { _revalidateUntil = now + TimeSpan.FromSeconds(30); Raise(now, "start", "Controller started; revalidating telemetry."); }
    }

    public void Acknowledge(DateTime now) => Start(now);

    /// <summary>System resumed from sleep: in-flight state is dropped and telemetry is revalidated before any write.</summary>
    public void OnResume(DateTime now)
    {
        if (State == ControllerState.Recovering) { _ticket = null; _verifyFrom = null; Raise(now, "inconclusive", "Sleep during verification."); }
        _signatureSince = null; _refGpuW = null; _revalidateUntil = now + RevalidateAfterResume;
        if (State is ControllerState.Recovering or ControllerState.Armed or ControllerState.Cooldown) Set(ControllerState.Monitoring, "revalidating after resume");
        Raise(now, "resume", "System resumed: revalidating for 60 s before any write.");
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
