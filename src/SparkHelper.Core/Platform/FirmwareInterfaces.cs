namespace SparkHelper.Core.Platform;

/// <summary>
/// Firmware interfaces a built-in provider can depend on. Each entry is a cheap, read-only presence check that needs no
/// administrator rights. A provider for another vendor adds one line here and then asks
/// <see cref="Sustained.PlatformIdentity.Has"/> for its ID, so identity fixtures in tests stay free of hardware calls.
/// </summary>
public static class FirmwareInterfaces
{
    static readonly (string Id, Func<bool> IsPresent)[] Probes =
    [
        (HpThermalProfile.InterfaceId, () => HpThermalProfile.IsPresent),
    ];

    public static IReadOnlySet<string> None { get; } = new HashSet<string>();

    /// <summary>The interfaces found on this machine. A probe that fails counts as absent.</summary>
    public static IReadOnlySet<string> Detect()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, isPresent) in Probes)
        {
            try { if (isPresent()) found.Add(id); }
            catch (Exception) { /* Unreadable: treated as absent, so nothing depending on it is enabled. */ }
        }
        return found;
    }
}
