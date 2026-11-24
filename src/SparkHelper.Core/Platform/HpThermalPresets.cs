using System.Globalization;
using SparkHelper.Core.Power;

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

    internal HpThermalPresets() : this(() => HpThermalProfile.IsPresent, HpThermalProfile.Get, HpThermalProfile.ApplyWithResult) { }

    internal HpThermalPresets(Func<bool> isPresent, Func<FirmwareThermal?> read, Func<FirmwareThermal, ProfileApplyStep> apply)
    {
        _isPresent = isPresent;
        _read = read;
        _apply = apply;
    }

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
