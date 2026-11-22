using System.Text.RegularExpressions;

namespace SparkHelper.Core.Sensors;

public sealed record CpuPowerReading(double Watts, string Scope)
{
    public string Source { get; init; } = "Windows energy meter";
    /// <summary>Performance-core and efficiency-core share of <see cref="Watts"/>, when the source splits it.</summary>
    public double? PCoreWatts { get; init; }
    public double? ECoreWatts { get; init; }
}

internal static partial class CpuPowerMeter
{
    public const string Counter = @"\Energy Meter(*)\Power";

    [GeneratedRegex(@"^RAPL_Package[0-9]+_PKG$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PackageRail();

    [GeneratedRegex(@"^CPU_CLUSTER_[0-9]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CoreRail();

    public static CpuPowerReading? Read(IEnumerable<(string Name, double? Milliwatts)> rails)
    {
        var packages = new List<double?>();
        var clusters = new List<double?>();
        foreach (var rail in rails)
        {
            if (PackageRail().IsMatch(rail.Name)) packages.Add(rail.Milliwatts);
            else if (CoreRail().IsMatch(rail.Name)) clusters.Add(rail.Milliwatts);
        }

        var values = packages.Count > 0 ? packages : clusters;
        if (values.Count == 0 || values.Any(value => value is not double mw || !double.IsFinite(mw) || mw < 0)) return null;
        double watts = values.Sum(value => value!.Value / 1000.0);
        // A zero CPU total can occur before the meter updates its first rate sample.
        return watts > 0 && double.IsFinite(watts) ? new(watts, packages.Count > 0 ? "CPU package" : "CPU cores") : null;
    }
}
