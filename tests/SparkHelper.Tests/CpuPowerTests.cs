using SparkHelper.Core.Sensors;
using Xunit;

namespace SparkHelper.Tests;

public class CpuPowerTests
{
    [Fact]
    public void PackageReadingsAreConvertedToWattsWithoutDoubleCountingOtherRails()
    {
        var reading = CpuPowerMeter.Read([
            ("RAPL_Package0_PKG", 2500), ("rapl_package1_pkg", 800),
            ("RAPL_Package0_PP0", 1200), ("RAPL_Package0_DRAM", 300),
            ("CPU_CLUSTER_0", 750), ("_Total", 5000),
        ]);

        Assert.NotNull(reading);
        Assert.Equal("CPU package", reading.Scope);
        Assert.Equal(3.3, reading.Watts, 3);
    }

    [Fact]
    public void ClusterReadingsReportCombinedCorePower()
    {
        var reading = CpuPowerMeter.Read([("CPU_CLUSTER_0", 1250), ("CPU_CLUSTER_1", 0), ("CPU_CLUSTER_2", 750), ("SYS", 25000)]);
        Assert.Equal(new CpuPowerReading(2, "CPU cores"), reading);
    }

    [Fact]
    public void MissingOrInvalidInputsStayUnavailable()
    {
        Assert.Null(CpuPowerMeter.Read([("SYS", 17000), ("SOC", 9000), ("GPU", 5000), ("RAPL_Package0_Core0_CORE", 1200)]));
        Assert.Null(CpuPowerMeter.Read([("CPU_CLUSTER_0", 1200), ("CPU_CLUSTER_1", null)]));
        Assert.Null(CpuPowerMeter.Read([("RAPL_Package0_PKG", 0)]));
        Assert.Null(CpuPowerMeter.Read([("RAPL_Package0_PKG", double.PositiveInfinity)]));
    }

    [Theory]
    [InlineData("CPU Power 8.924 Watts", "CPU Power", "Watts", 8.924)]
    [InlineData("CPU-Stromverbrauch 8,924 Watt", "CPU-Stromverbrauch", "Watt", 8.924)]
    [InlineData("CPU Power -1 Watts", "CPU Power", "Watts", null)]
    [InlineData("CPU Power N/A Watts", "CPU Power", "Watts", null)]
    [InlineData("GPU Power 8.924 Watts", "CPU Power", "Watts", null)]
    [InlineData("CPU Power 8.924 Volts", "CPU Power", "Watts", null)]
    public void NvidiaAppTileMatchesTheCpuMetricAndWatts(string name, string label, string unit, double? expected)
    {
        Assert.Equal(expected, NvidiaAppCpuPower.ParseTile(name, label, unit));
    }

    [Fact]
    public void NvidiaAppTileRequiresChangeAndExpiresAfterItFreezesOrCloses()
    {
        var tracker = new NvidiaAppCpuPower.Freshness();
        Assert.Null(tracker.Observe(8.924, 0));
        Assert.Null(tracker.Observe(8.924, 1_000));
        Assert.Equal(7.035, tracker.Observe(7.035, 2_000));
        Assert.Equal(7.035, tracker.Observe(7.035, 13_000));
        Assert.Null(tracker.Observe(7.035, 14_000));
        Assert.Equal(3.413, tracker.Observe(3.413, 15_000));
        Assert.Null(tracker.Observe(null, 16_000));
        Assert.Null(tracker.Observe(3.413, 17_000));
        Assert.Equal(1.25, tracker.Observe(1.25, 18_000));
    }
}
