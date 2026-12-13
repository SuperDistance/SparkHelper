using SparkHelper.Core.Sustained;

namespace SparkHelper.Core.Platform;

/// <summary>
/// The laptop SparkHelper's HP firmware code and tuned profiles were measured on: HP OmniBook X 14-ks, board 8F22,
/// native Windows on Arm (RTX Spark N1X). Everything HP-specific checks this before it treats a value as validated.
/// </summary>
public static class HpOmniBookX14
{
    public const string Board = "8F22";

    /// <summary>Null when <paramref name="id"/> is this model; otherwise which part does not match.</summary>
    public static string? Mismatch(PlatformIdentity id)
    {
        bool hp = id.Manufacturer?.Contains("HP", StringComparison.OrdinalIgnoreCase) == true;
        bool model = id.Model?.Contains("OmniBook X", StringComparison.OrdinalIgnoreCase) == true &&
                     id.Model.Contains("14-ks", StringComparison.OrdinalIgnoreCase);
        if (!hp || !model) return $"Not an HP OmniBook X 14-ks ({id.Manufacturer} {id.Model})";
        if (!string.Equals(id.Board?.Trim(), Board, StringComparison.OrdinalIgnoreCase))
            return $"Board {id.Board ?? "unknown"} is not {Board}";
        if (!id.Architecture.Equals("Arm64", StringComparison.OrdinalIgnoreCase))
            return $"{id.Architecture} OS; the N1X controls need native Windows on Arm";
        return null;
    }
}
