using System.Text.Json;
using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;

namespace SparkHelper.Core.Sustained;

/// <summary>A pending "re-send the thermal profile" request from the (unelevated) app to the elevated tuning helper.</summary>
public sealed record ReassertRequest(string Id, DateTime RequestedAt, string Reason, string ProviderId);

/// <summary>What the helper did with a request (stored in helper-state.json, written only by the helper).</summary>
public sealed record ReassertResult(string Id, DateTime At, bool Ok, string Message);

/// <summary>
/// The narrow privileged API: the only firmware write the sustained feature can cause is "re-send the active profile's
/// thermal preset through its locally validated OEM provider". The elevated side re-checks every guard
/// itself, so a forged or stale request file cannot bypass them.
/// </summary>
public static class ReassertGate
{
    public static readonly TimeSpan RequestMaxAge = TimeSpan.FromSeconds(90);

    public static string RequestPath => Path.Combine(AppConfig.Folder, "sustained-provider-request.json");

    /// <summary>Versions before the provider registry wrote requests to this name; a leftover one is never read.</summary>
    public static void RemoveLegacyRequest()
    {
        try { File.Delete(Path.Combine(AppConfig.Folder, "sustained-request.json")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Null when the elevated side may write now; otherwise why not.</summary>
    public static string? Check(AppConfig cfg, bool onAc, SustainedSupport support, DateTime? lastWrite, DateTime now, ReassertRequest? req,
                                double? batteryC, double? socC)
    {
        var s = (cfg.Sustained ?? new()).Normalized();
        if (req is null) return "no request";
        if (now - req.RequestedAt > RequestMaxAge || req.RequestedAt > now + TimeSpan.FromSeconds(5)) return "request expired";
        if (!support.Available) return support.Compatibility.Reason;
        var provider = support.Provider!;
        if (!string.Equals(req.ProviderId, provider.Id, StringComparison.Ordinal)) return "request is for another sustained provider";
        if (!s.WritesEnabled || !s.ApprovedFor(provider.Id)) return "experimental writes not enabled (mode, approval or dry run)";
        if (!onAc) return "not on AC";
        if (cfg.Suspended) return "Windows defaults are active (Restore/exit)";
        if (cfg.Find(cfg.CurrentMode) is not { } profile) return "no active profile";
        if (provider.Refusal(profile.ThermalPreset) is string why) return why;
        if (socC is not double soc || !double.IsFinite(soc) || soc <= 0) return "SoC temperature unavailable";
        if (soc >= s.SuspendC) return $"SoC {soc:0} °C ≥ {s.SuspendC:0} °C";
        if (batteryC is not double temperature || !double.IsFinite(temperature) || temperature <= 0)
            return "battery temperature unavailable";
        if (batteryC >= s.BatteryMaxC) return $"battery {batteryC:0} °C ≥ {s.BatteryMaxC:0} °C";
        if (lastWrite is DateTime lw && now - lw < TimeSpan.FromSeconds(s.MinIntervalSec - 5)) return $"rate limit: last write {(now - lw).TotalSeconds:0} s ago";
        return null;
    }

    // Ordinary helper runs also refresh the battery temperature the app shows. Only the provider that recognizes this
    // laptop is asked: its firmware call and byte layout were checked on that model and nowhere else.
    public static double? RecordBattery() => RecordBattery(SustainedProviderRegistry.BuiltIn.Resolve(PlatformIdentity.Current).Provider);

    static double? RecordBattery(ISustainedProvider? provider)
    {
        double? c;
        try { c = provider?.ReadBatteryC(); }
        catch (Exception) { c = null; }
        HelperState.Update(st => st.Battery = new BatteryTempState(DateTime.Now, c));
        return c;
    }

    public static void WriteRequest(ReassertRequest r)
    {
        using var held = AppConfig.ConfigLock.Acquire();
        string tmp = RequestPath + $".{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(r));
        File.Move(tmp, RequestPath, overwrite: true);
    }

    /// <summary>Reads and deletes the request (each request is acted on at most once).</summary>
    public static ReassertRequest? TakeRequest()
    {
        using var held = AppConfig.ConfigLock.Acquire();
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
        var support = SustainedProviderRegistry.BuiltIn.Resolve(PlatformIdentity.Current);
        var battery = RecordBattery(support.Provider);
        double? soc = null;
        if (support.Available)
        {
            try { soc = support.Provider!.SocTemperature(Sensors.SensorHub.ReadThermalZones()).C; }
            catch (Exception) { /* A missing reading refuses the request below. */ }
        }
        // Serialize the final profile/consent/rate check, write, and attempt record across elevated callers.
        using var held = AppConfig.ConfigLock.Acquire();
        bool stillOnAc = onAc && Sensors.SensorHub.ReadBattery()?.AcOnline == true;
        var (result, attempted) = Execute(AppConfig.Load(), stillOnAc, support, HelperState.Load().LastReassert?.At,
            DateTime.Now, req, battery, soc);
        // LastReassert = last attempted write (rate limit counts failed writes too); LastReassertResult = last answer.
        HelperState.Update(st => { if (attempted) st.LastReassert = result; st.LastReassertResult = result; });
        return $"sustained: {result.Message} ({req.Reason})";
    }

    internal static (ReassertResult Result, bool Attempted) Execute(AppConfig cfg, bool onAc, SustainedSupport support,
        DateTime? lastWrite, DateTime now, ReassertRequest request, double? battery, double? soc)
    {
        var why = Check(cfg, onAc, support, lastWrite, now, request, battery, soc);
        if (why is not null) return (new(request.Id, now, false, $"refused: {why}"), false);
        try
        {
            var step = support.Provider!.Reassert(cfg.Find(cfg.CurrentMode)!.ThermalPreset);
            return (new(request.Id, DateTime.Now, step.Status == Power.ProfileStepStatus.Applied, step.Message), true);
        }
        catch (Exception ex) { return (new(request.Id, DateTime.Now, false, $"Recovery failed: {ex.Message}"), true); }
    }
}

/// <summary>App side: hands the write to the installed tuning helper (no UAC) and polls helper-state.json.</summary>
public sealed class HelperReasserter : IProfileReasserter
{
    public ReassertTicket Start(string providerId, string reason, DateTime now)
    {
        if (!Service.TuningHelper.IsInstalled) return new(false, "tuning helper not installed", now);
        var req = new ReassertRequest(Guid.NewGuid().ToString("N"), DateTime.Now, Shorten(reason), providerId);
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

    public ReassertTicket Start(string providerId, string reason, DateTime now)
    {
        if (!Elevation.IsElevated) return new(false, "not elevated", now);
        var req = new ReassertRequest(Guid.NewGuid().ToString("N"), DateTime.Now, reason, providerId);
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
    public ReassertTicket Start(string providerId, string reason, DateTime now) => new(false, "no write path available", now);
    public ReassertOutcome? Poll(ReassertTicket ticket, DateTime now) => null;
}
