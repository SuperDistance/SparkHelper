using System.Globalization;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sustained;

namespace SparkHelper.Core.Platform;

/// <summary>Normal thermal presets for the HP BIOS WMI interface.</summary>
public sealed class HpThermalPresets : IThermalPresets
{
    public const string ProviderId = "hp";
    const string DefaultPresetId = "adaptive";

    static readonly (string Id, FirmwareThermal Mode)[] Modes =
    [
        (DefaultPresetId, FirmwareThermal.Adaptive),
        ("performance", FirmwareThermal.Performance),
        ("balanced", FirmwareThermal.Balanced),
        ("cool", FirmwareThermal.Cool),
        ("quiet", FirmwareThermal.Quiet),
    ];

    static readonly ThermalPresetProvider Catalog = new(ProviderId, "HP firmware thermal profile", Array.AsReadOnly(Modes.Select(p =>
        new ThermalPreset(p.Id, HpThermalProfile.Label(p.Mode), HpThermalProfile.LimitsPower(p.Mode) ? HpThermalProfile.PowerLimitWarning : null))
        .ToArray()), DefaultPresetId);

    readonly Func<bool> _isPresent;
    readonly Func<FirmwareThermal?> _read;
    readonly Func<FirmwareThermal, ProfileApplyStep> _apply;
    readonly Func<PlatformIdentity, string?> _unvalidated;

    internal HpThermalPresets() : this(() => HpThermalProfile.IsPresent, HpThermalProfile.Get, HpThermalProfile.ApplyWithResult, NotValidatedOn) { }

    /// <summary>For tests: without <paramref name="unvalidated"/> the fixture counts as the validated laptop.</summary>
    internal HpThermalPresets(Func<bool> isPresent, Func<FirmwareThermal?> read, Func<FirmwareThermal, ProfileApplyStep> apply,
        Func<PlatformIdentity, string?>? unvalidated = null)
    {
        _isPresent = isPresent;
        _read = read;
        _apply = apply;
        _unvalidated = unvalidated ?? (_ => null);
    }

    /// <summary>
    /// HP's BIOS WMI class exists on most HP laptops, but the values of command 0x4C and what each one does to the fan
    /// and power tables were measured on one model. Anywhere else the presets are experimental.
    /// </summary>
    internal static string? NotValidatedOn(PlatformIdentity identity) => HpOmniBookX14.Mismatch(identity) is null ? null
        : $"HP's thermal-profile command was validated only on the HP OmniBook X 14-ks (board {HpOmniBookX14.Board}). " +
          $"This is {identity.Describe()}, where the same values may select different fan and power tables.";

    /// <summary>Translates the old HP fan-mode setting without turning invalid values into a firmware default.</summary>
    public static ThermalPresetSelection? FromLegacy(FirmwareThermal? mode)
    {
        if (mode is not { } legacy) return null;
        foreach (var (id, value) in Modes)
            if (value == legacy) return new(ProviderId, id);
        return new(ProviderId, $"legacy-{((int)legacy).ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>Returns the legacy HP value for a recognized HP preset.</summary>
    public static FirmwareThermal? ToLegacy(ThermalPresetSelection? selection) =>
        selection is not null && string.Equals(selection.ProviderId, ProviderId, StringComparison.OrdinalIgnoreCase) ? FindMode(selection.PresetId) : null;

    ThermalPresetProvider IThermalPresets.Description => Catalog;
    bool IThermalPresets.IsPresent => _isPresent();
    string? IThermalPresets.Unvalidated(PlatformIdentity identity) => _unvalidated(identity);

    string? IThermalPresets.ParseAlias(string word)
    {
        try { return FromLegacy(HpThermalProfile.Parse(word))?.PresetId; }
        catch (ArgumentException) { return null; }
    }

    string? IThermalPresets.ReadCurrentId() => FromLegacy(_read())?.PresetId;

    ProfileApplyStep IThermalPresets.Apply(string presetId) => FindMode(presetId) is { } mode
        ? _apply(mode)
        : new("fanMode", ProfileStepStatus.Skipped, $"HP firmware thermal preset '{presetId}' is unavailable.");

    static FirmwareThermal? FindMode(string? id)
    {
        foreach (var (presetId, mode) in Modes)
            if (string.Equals(presetId, id, StringComparison.OrdinalIgnoreCase)) return mode;
        return null;
    }
}
