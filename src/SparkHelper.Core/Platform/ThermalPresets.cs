using SparkHelper.Core.Power;
using SparkHelper.Core.Sustained;

namespace SparkHelper.Core.Platform;

/// <summary>A portable setting that identifies a preset within its firmware provider.</summary>
public sealed record ThermalPresetSelection(string ProviderId, string PresetId);

public sealed record ThermalPreset(string Id, string Label, string? Warning = null);

public sealed record ThermalPresetProvider(string Id, string Label, IReadOnlyList<ThermalPreset> Presets, string DefaultPresetId);

public enum ThermalPresetResolutionStatus
{
    Resolved, Unavailable, Ambiguous, ProviderMismatch, UnknownPreset, DetectionFailed,
    /// <summary>The provider's interface is present, but on a laptop it was not validated on and the user has not opted in.</summary>
    ExperimentalNotEnabled,
}

/// <summary>
/// A provider found on a laptop its preset values were not validated on. Nothing is read or written through it until
/// the user enables it for this laptop (<see cref="ApprovalKey"/> is what gets stored; empty when the laptop could
/// not be identified, in which case it cannot be enabled).
/// </summary>
public sealed record ThermalExperimentalState(ThermalPresetProvider Provider, string Reason, string ApprovalKey, bool Enabled);

public sealed record ThermalPresetResolution(
    ThermalPresetResolutionStatus Status, ThermalPresetProvider? Provider, ThermalPreset? Preset, string Message)
{
    public ThermalPresetSelection? Selection => Status == ThermalPresetResolutionStatus.Resolved && Provider is { } provider && Preset is { } preset
        ? new(provider.Id, preset.Id) : null;
}

// Implementations are compiled into the application. Configuration only supplies IDs from their preset catalogs.
// The catalog is fixed and contains unique preset IDs. The registry isolates exceptions from firmware I/O.
internal interface IThermalPresets
{
    ThermalPresetProvider Description { get; }
    /// <summary>The firmware interface exists. Cheap, read-only, no administrator rights.</summary>
    bool IsPresent { get; }
    /// <summary>
    /// Null when the preset values were validated on this exact laptop. Otherwise one sentence naming the laptop they
    /// were validated on: the registry then treats the provider as experimental and calls nothing until the user opts
    /// in. An interface being present says nothing about what its values do on another model.
    /// </summary>
    string? Unvalidated(PlatformIdentity identity);
    string? ParseAlias(string word) => null;
    string? ReadCurrentId();
    ProfileApplyStep Apply(string presetId);
}

/// <summary>Discovers the local firmware provider and validates selections before normal firmware operations.</summary>
public sealed class ThermalPresetRegistry
{
    /// <summary>The providers compiled into SparkHelper. To support another vendor, add its provider to this list.</summary>
    public static ThermalPresetRegistry BuiltIn { get; } = new(
        () => PlatformIdentity.Current,
        key => string.Equals(Config.AppConfig.Load().ExperimentalThermalPresets, key, StringComparison.Ordinal),
        new HpThermalPresets());

    readonly IThermalPresets[] _providers;
    readonly Func<PlatformIdentity> _identity;
    readonly Func<string, bool> _experimentalEnabled;

    /// <summary>For tests: an unknown laptop on which nothing experimental is enabled.</summary>
    internal ThermalPresetRegistry(params IThermalPresets[] providers) : this(() => PlatformIdentity.Unknown, _ => false, providers) { }

    internal ThermalPresetRegistry(Func<PlatformIdentity> identity, Func<string, bool> experimentalEnabled, params IThermalPresets[] providers)
    {
        _identity = identity;
        _experimentalEnabled = experimentalEnabled;
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in providers)
        {
            var catalog = provider.Description;
            if (!ids.Add(catalog.Id))
                throw new ArgumentException($"Duplicate thermal provider ID '{catalog.Id}'.", nameof(providers));
            var presets = catalog.Presets.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (presets.Count != catalog.Presets.Count || !presets.Contains(catalog.DefaultPresetId))
                throw new ArgumentException($"Provider '{catalog.Id}' must declare unique preset IDs and a default in its catalog.", nameof(providers));
        }
        _providers = providers.ToArray();
    }

    /// <summary>
    /// Non-null when the one provider present here was not validated on this laptop: why, and whether the user enabled
    /// it. Null on a validated laptop, with no provider, and when detection fails.
    /// </summary>
    public ThermalExperimentalState? Experimental()
    {
        try
        {
            var present = _providers.Where(provider => provider.IsPresent).Take(2).ToArray();
            return present.Length == 1 ? ExperimentalFor(present[0]) : null;
        }
        catch (Exception) { return null; }
    }

    ThermalExperimentalState? ExperimentalFor(IThermalPresets backend)
    {
        var identity = _identity();
        if (backend.Unvalidated(identity) is not string reason) return null;
        // An opt-in is tied to maker, model and board. Without them the key would be "hp|||" and match every laptop
        // whose identity cannot be read, so there is nothing to enable yet.
        if (!identity.Identified)
            return new(backend.Description, reason + " " + UnidentifiedNote, "", false);
        string key = ApprovalKey(backend.Description.Id, identity);
        return new(backend.Description, reason, key, _experimentalEnabled(key));
    }

    public const string UnidentifiedNote = "Windows did not report this laptop's maker, model or board, so it cannot be enabled yet.";

    /// <summary>Ties an opt-in to one provider on one laptop model, so a copied config.json enables nothing elsewhere.</summary>
    internal static string ApprovalKey(string providerId, PlatformIdentity identity) =>
        $"{providerId}|{identity.Manufacturer}|{identity.Model}|{identity.Board}";

    /// <summary>Resolves a saved selection. A null selection requests the local provider's default.</summary>
    public ThermalPresetResolution Resolve(ThermalPresetSelection? selection) => ResolveLocal(selection).Resolution;

    /// <summary>Checks and canonicalizes a registered pair without querying the local hardware.</summary>
    public ThermalPresetSelection? TryNormalizeRegistered(ThermalPresetSelection selection)
    {
        var provider = _providers.FirstOrDefault(p => Matches(p.Description.Id, selection.ProviderId))?.Description;
        if (provider is null) return null;
        var preset = FindPreset(provider, selection.PresetId);
        return preset is null ? null : new(provider.Id, preset.Id);
    }

    /// <summary>Parses a preset ID or command alias on the local provider, optionally qualified as provider:preset.</summary>
    public ThermalPresetSelection Parse(string word)
    {
        var (backend, local) = ResolveLocal(null);
        if (backend is null) throw new InvalidOperationException(local.Message);

        var provider = backend.Description;
        int separator = word.IndexOf(':');
        if (separator >= 0 && !Matches(provider.Id, word[..separator].Trim()))
            throw new ArgumentException($"Firmware provider '{word[..separator].Trim()}' is unavailable on this laptop.");

        string presetWord = word[(separator + 1)..].Trim();
        var preset = FindPreset(provider, presetWord) ?? FindPreset(provider, backend.ParseAlias(presetWord));
        if (preset is null)
            throw new ArgumentException($"Choose a firmware thermal preset: {string.Join(", ", provider.Presets.Select(p => p.Id))}.");
        return new(provider.Id, preset.Id);
    }

    /// <summary>Reads the active preset when a single provider is present and its firmware answers. May need elevation.</summary>
    public ThermalPreset? ReadCurrent()
    {
        var (backend, _) = ResolveLocal(null);
        if (backend is null) return null;
        try { return FindPreset(backend.Description, backend.ReadCurrentId()); }
        catch (Exception) { return null; }
    }

    /// <summary>Resolves again in the writing process and applies the exact local preset when compatible.</summary>
    public ProfileApplyStep Apply(ThermalPresetSelection? selection)
    {
        var (backend, result) = ResolveLocal(selection);
        if (backend is null || result.Preset is not { } preset)
        {
            var status = result.Status == ThermalPresetResolutionStatus.DetectionFailed ? ProfileStepStatus.Failed : ProfileStepStatus.Skipped;
            return new("fanMode", status, result.Message);
        }

        try { return backend.Apply(preset.Id); }
        catch (Exception e)
        {
            return new("fanMode", ProfileStepStatus.Failed, $"Firmware thermal preset {preset.Label}: {e.Message.Trim()}");
        }
    }

    (IThermalPresets? Backend, ThermalPresetResolution Resolution) ResolveLocal(ThermalPresetSelection? selection)
    {
        IThermalPresets[] providers;
        try { providers = _providers.Where(provider => provider.IsPresent).Take(2).ToArray(); }
        catch (Exception e)
        {
            return (null, new(ThermalPresetResolutionStatus.DetectionFailed, null, null, $"Firmware thermal provider detection failed: {e.Message.Trim()}"));
        }
        if (providers.Length == 0)
            return (null, new(ThermalPresetResolutionStatus.Unavailable, null, null, "Compatible firmware thermal preset provider unavailable."));
        if (providers.Length > 1)
            return (null, new(ThermalPresetResolutionStatus.Ambiguous, null, null, "Multiple firmware thermal preset providers match this laptop."));

        var backend = providers[0];
        var provider = backend.Description;
        ThermalExperimentalState? experimental;
        try { experimental = ExperimentalFor(backend); }
        catch (Exception e)
        {
            return (null, new(ThermalPresetResolutionStatus.DetectionFailed, null, null, $"Firmware thermal provider detection failed: {e.Message.Trim()}"));
        }
        if (experimental is { Enabled: false })
            return (null, new(ThermalPresetResolutionStatus.ExperimentalNotEnabled, provider, null, experimental.ApprovalKey.Length == 0
                ? $"{experimental.Reason} Nothing is read or written."
                : $"{experimental.Reason} Nothing is read or written until you enable experimental firmware presets (Tuning & settings, or 'spark fan experimental on')."));
        if (selection is not null && !Matches(provider.Id, selection.ProviderId))
            return (null, new(ThermalPresetResolutionStatus.ProviderMismatch, provider, null,
                $"Saved firmware provider '{selection.ProviderId}' does not match this laptop's '{provider.Id}' provider."));

        string? id = selection is null ? provider.DefaultPresetId : selection.PresetId;
        var preset = FindPreset(provider, id);
        return preset is null
            ? (null, new(ThermalPresetResolutionStatus.UnknownPreset, provider, null, $"Firmware thermal preset '{id}' is unavailable for '{provider.Id}'."))
            : (backend, new(ThermalPresetResolutionStatus.Resolved, provider, preset, preset.Label));
    }

    static ThermalPreset? FindPreset(ThermalPresetProvider provider, string? id) =>
        provider.Presets.FirstOrDefault(preset => Matches(preset.Id, id));

    static bool Matches(string first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}
