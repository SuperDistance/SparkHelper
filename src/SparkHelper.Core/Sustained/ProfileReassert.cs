using System.Text.Json;
using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;

namespace SparkHelper.Core.Sustained;

/// <summary>A pending "re-send the thermal profile" request from the (unelevated) app to the elevated tuning helper.</summary>
public sealed record ReassertRequest(string Id, DateTime RequestedAt, string Reason);

/// <summary>What the helper did with a request (stored in helper-state.json, written only by the helper).</summary>
public sealed record ReassertResult(string Id, DateTime At, bool Ok, string Message);

/// <summary>
/// The narrow privileged API: the only firmware write the sustained feature can cause is "re-send the active profile's
/// HP thermal-profile value" (WMI 0x4C, the same call a profile switch makes). The elevated side re-checks every guard
/// itself, so a forged or stale request file cannot bypass them.
/// </summary>
public static class ReassertGate
{
    public static readonly TimeSpan RequestMaxAge = TimeSpan.FromSeconds(90);

    public static string RequestPath => Path.Combine(AppConfig.Folder, "sustained-request.json");

    /// <summary>Null when the elevated side may write now; otherwise why not.</summary>
    public static string? Check(AppConfig cfg, bool onAc, Compatibility compat, DateTime? lastWrite, DateTime now, ReassertRequest? req,
                                double? batteryC = null, bool batteryRequired = true)
    {
        var s = (cfg.Sustained ?? new()).Normalized();
        if (req is null) return "no request";
        if (now - req.RequestedAt > RequestMaxAge || req.RequestedAt > now + TimeSpan.FromSeconds(5)) return "request expired";
        if (!s.WritesEnabled) return "experimental writes not enabled (mode, approval or dry run)";
        if (!compat.ControlAllowed) return compat.Reason;
        if (!onAc) return "not on AC";
        if (cfg.Suspended) return "Windows defaults are active (Restore/exit)";
        var target = TargetMode(cfg);
        if (target is null) return "the active profile has no compatible HP thermal preset";
        if (HpThermalProfile.LimitsPower(target)) return "profile uses a power-limited fan mode (Cool/Quiet)";
        if (batteryC is null && batteryRequired) return "battery temperature unavailable";
        if (batteryC >= s.BatteryMaxC) return $"battery {batteryC:0} °C ≥ {s.BatteryMaxC:0} °C";
        if (lastWrite is DateTime lw && now - lw < TimeSpan.FromSeconds(s.MinIntervalSec - 5)) return $"rate limit: last write {(now - lw).TotalSeconds:0} s ago";
        return null;
    }

    /// <summary>Elevated: reads the battery temperature (HP WMI 0x07) and records it in helper-state.json.</summary>
    public static double? RecordBattery()
    {
        if (!HpThermalProfile.IsPresent) return null;
        double? c = HpBattery.ReadTemperatureC();
        HelperState.Update(st => st.Battery = new BatteryTempState(DateTime.Now, c));
        return c;
    }

    /// <summary>The value that is re-sent: the active profile's fan mode (firmware default Adaptive when unset).</summary>
    public static FirmwareThermal? TargetMode(AppConfig cfg)
    {
        if (cfg.Find(cfg.CurrentMode) is not { } profile) return null;
        return profile.ThermalPreset is null ? FirmwareThermal.Adaptive : profile.FanMode;
    }

    public static void WriteRequest(ReassertRequest r)
    {
        Directory.CreateDirectory(AppConfig.Folder);
        string tmp = RequestPath + $".{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(r));
        File.Move(tmp, RequestPath, overwrite: true);
    }

    /// <summary>Reads and deletes the request (each request is acted on at most once).</summary>
    public static ReassertRequest? TakeRequest()
    {
        try
        {
            if (!File.Exists(RequestPath)) return null;
            var r = JsonSerializer.Deserialize<ReassertRequest>(File.ReadAllText(RequestPath));
            File.Delete(RequestPath);
            return r;
        }
        catch { try { File.Delete(RequestPath); } catch { } return null; }
    }

    /// <summary>
    /// Elevated: handle a pending request (tuning helper run, or an elevated CLI). Returns a log line, or null when there
    /// was no request.
    /// </summary>
    public static string? HandlePending(bool onAc)
    {
        var req = TakeRequest();
        if (req is null) return null;
        var cfg = AppConfig.Load();
        var state = HelperState.Load();
        var now = DateTime.Now;
        var compat = HpN1xCompatibility.Evaluate(PlatformIdentity.Read());
        double? battery = RecordBattery();
        string? why = Check(cfg, onAc, compat, state.LastReassert?.At, now, req, battery);
        ReassertResult result;
        if (why is not null) result = new(req.Id, now, false, $"refused: {why}");
        else
        {
            var step = HpThermalProfile.Reassert(TargetMode(cfg)!.Value);
            result = new(req.Id, DateTime.Now, step.Status == Power.ProfileStepStatus.Applied, step.Message);
        }
        // LastReassert = last attempted write (rate limit counts failed writes too); LastReassertResult = last answer.
        HelperState.Update(st => { if (why is null) st.LastReassert = result; st.LastReassertResult = result; });
        return $"sustained: {result.Message} ({req.Reason})";
    }
}

/// <summary>App side: hands the write to the installed tuning helper (no UAC) and polls helper-state.json.</summary>
public sealed class HelperReasserter : IProfileReasserter
{
    public ReassertTicket Start(string reason, DateTime now)
    {
        if (!Service.TuningHelper.IsInstalled) return new(false, "tuning helper not installed", now);
        var req = new ReassertRequest(Guid.NewGuid().ToString("N"), DateTime.Now, Shorten(reason));
        ReassertGate.WriteRequest(req);
        return Service.TuningHelper.TriggerApply()
            ? new(true, "requested via tuning helper", now, req.Id)
            : new(false, "could not start the tuning helper task", now);
    }

    public ReassertOutcome? Poll(ReassertTicket ticket, DateTime now) =>
        HelperState.Load().LastReassertResult is { } r && r.Id == ticket.Id ? new(r.Ok, r.Message, r.At) : null;

    static string Shorten(string s) => s.Length <= 160 ? s : s[..160];
}

/// <summary>Elevated process (e.g. an elevated `spark sustained watch`): writes directly, with the same gate.</summary>
public sealed class DirectReasserter : IProfileReasserter
{
    ReassertOutcome? _last;

    public ReassertTicket Start(string reason, DateTime now)
    {
        if (!Elevation.IsElevated) return new(false, "not elevated", now);
        var req = new ReassertRequest(Guid.NewGuid().ToString("N"), DateTime.Now, reason);
        ReassertGate.WriteRequest(req);
        string? log = ReassertGate.HandlePending(Power.ModeManager.OnAc());
        var r = HelperState.Load().LastReassertResult;
        _last = r is not null && r.Id == req.Id ? new(r.Ok, r.Message, r.At) : new(false, log ?? "no result", DateTime.Now);
        return new(true, "written directly (elevated)", now, req.Id);
    }

    public ReassertOutcome? Poll(ReassertTicket ticket, DateTime now) => _last;
}

/// <summary>Never writes: used in tests and whenever no write path exists.</summary>
public sealed class NoReasserter : IProfileReasserter
{
    public ReassertTicket Start(string reason, DateTime now) => new(false, "no write path available", now);
    public ReassertOutcome? Poll(ReassertTicket ticket, DateTime now) => null;
}
