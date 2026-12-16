using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;

namespace SparkHelper.Core.Sustained;

/// <summary>A built-in OEM strategy for guarded recovery by reasserting a thermal preset.</summary>
public interface ISustainedProvider
{
    string Id { get; }
    string ApprovalText { get; }
    ThermalPresetSelection PerformancePreset { get; }
    Compatibility Probe(PlatformIdentity identity);
    bool Recognizes(ThermalPresetSelection? preset);
    string? Refusal(ThermalPresetSelection? preset);
    (double? C, string? Source) SocTemperature(IReadOnlyDictionary<string, double> zones);
    double? ReadBatteryC();
    ProfileApplyStep Reassert(ThermalPresetSelection? preset);
    Classification Classify(IReadOnlyList<SustainedSample> window, uint? capMhz, ThermalPresetSelection? preset);
    string? DetectDecline(IReadOnlyList<SustainedSample> window, Classification classification, DateTime? lastWrite, double? reference);
    RecoveryVerdict Verify(IReadOnlyList<SustainedSample> before, IReadOnlyList<SustainedSample> after, double? reference);
}

/// <param name="Recovered">true/false, or null when not judged.</param>
/// <param name="NothingToRecover">Not judged because the GPU was not limited before the write: the write held power.</param>
public sealed record RecoveryVerdict(bool? Recovered, string Message, double? Reference = null, bool NothingToRecover = false);

public sealed record SustainedSupport(ISustainedProvider? Provider, Compatibility Compatibility)
{
    public bool Available => Provider is not null && Compatibility.ControlAllowed;
    public Classification Classify(IReadOnlyList<SustainedSample> samples, uint? cap, ThermalPresetSelection? preset) =>
        Provider?.Classify(samples, cap, preset) ?? ThrottleClassifier.Classify(samples, cap);
}

public sealed class SustainedProviderRegistry
{
    /// <summary>The providers compiled into SparkHelper. To support another laptop, add its provider to this list.</summary>
    public static SustainedProviderRegistry BuiltIn { get; } = new(new HpN1xSustainedProvider());
    readonly ISustainedProvider[] _providers;
    internal IReadOnlyList<ISustainedProvider> Providers => _providers;

    internal SustainedProviderRegistry(params ISustainedProvider[] providers)
    {
        if (providers.Any(p => string.IsNullOrWhiteSpace(p.Id)) ||
            providers.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != providers.Length)
            throw new ArgumentException("Sustained providers require distinct, nonempty IDs.", nameof(providers));
        _providers = providers.ToArray();
    }

    /// <summary>Looks up the policy for an offline recording. This does not probe or grant hardware access.</summary>
    public ISustainedProvider? FindForReplay(string id) =>
        _providers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public SustainedSupport Resolve(PlatformIdentity identity)
    {
        SustainedSupport? match = null;
        var unsupported = new List<(string Id, string Reason)>();
        foreach (var provider in _providers)
        {
            Compatibility result;
            try { result = provider.Probe(identity); }
            catch (Exception) { return Unavailable($"Sustained provider {provider.Id} could not verify this laptop."); }
            if (result.Level == CompatibilityLevel.Unsupported) { unsupported.Add((provider.Id, result.Reason)); continue; }
            if (match is not null) return Unavailable("Multiple sustained providers matched this laptop. Monitor only.");
            match = new(provider, result);
        }
        if (match is not null) return match;
        // Say why: with one provider its own reason, with several each provider's, so adding a provider never hides them.
        return unsupported.Count switch
        {
            0 => Unavailable("No sustained provider recognizes this laptop. Monitor only."),
            1 => Unavailable(unsupported[0].Reason),
            _ => Unavailable("No sustained provider recognizes this laptop. " + string.Join(" ", unsupported.Select(u => $"[{u.Id}] {u.Reason}"))),
        };
    }

    static SustainedSupport Unavailable(string message) => new(null, new(CompatibilityLevel.Unsupported, message));
}
