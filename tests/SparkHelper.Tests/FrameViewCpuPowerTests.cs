using System.Runtime.InteropServices;
using SparkHelper.Core.Sensors;
using Xunit;
using Sample = SparkHelper.Core.Sensors.FrameViewCpuPower.CpuPwrV1;

namespace SparkHelper.Tests;

public class FrameViewCpuPowerTests
{
    static Sample S(ulong t, double e, double p, double pkg = 0) => new() { Timestamp = t, ECoreW = e, PCoreW = p, PackageW = pkg };

    [Fact]
    public void LayoutMatchesFvSdkHeader()
    {
        // CPUPwr_v1 : BaseMetric_v1 { uint baseversion; u64 mTimestamp; } { uint version; double pkg, e, p; }
        Assert.Equal(48, Marshal.SizeOf<Sample>());
        Assert.Equal(8, (int)Marshal.OffsetOf<Sample>(nameof(Sample.Timestamp)));
        Assert.Equal(16, (int)Marshal.OffsetOf<Sample>(nameof(Sample.Version)));
        Assert.Equal(24, (int)Marshal.OffsetOf<Sample>(nameof(Sample.PackageW)));
        Assert.Equal(32, (int)Marshal.OffsetOf<Sample>(nameof(Sample.ECoreW)));
        Assert.Equal(40, (int)Marshal.OffsetOf<Sample>(nameof(Sample.PCoreW)));
    }

    [Fact]
    public void AveragesCoreSamplesAndSkipsEmptyOnes()
    {
        ulong last = 0;
        var r = FrameViewCpuPower.Combine([S(10, 0.2, 12.0), S(20, 0, 0), S(30, 0.4, 10.0)], ref last);
        Assert.NotNull(r);
        Assert.Equal("CPU cores", r.Scope);
        Assert.Equal(FrameViewCpuPower.Source, r.Source);
        Assert.Equal(11.3, r.Watts, 3);
        Assert.Equal(11.0, r.PCoreWatts!.Value, 3);
        Assert.Equal(0.3, r.ECoreWatts!.Value, 3);
        Assert.Equal(30UL, last);
    }

    [Fact]
    public void RepeatedSamplesAreNotCountedTwice()
    {
        ulong last = 0;
        Assert.NotNull(FrameViewCpuPower.Combine([S(10, 0.1, 1.6)], ref last));
        Assert.Null(FrameViewCpuPower.Combine([S(10, 0.1, 1.6)], ref last));
        Assert.Equal(5.0, FrameViewCpuPower.Combine([S(10, 0.1, 1.6), S(11, 0, 5.0)], ref last)!.Watts, 3);
    }

    [Fact]
    public void PackagePowerIsUsedWhenThereIsNoCoreSplit()
    {
        ulong last = 0;
        var r = FrameViewCpuPower.Combine([S(1, 0, 0, 35.5)], ref last);
        Assert.Equal(new CpuPowerReading(35.5, "CPU package") { Source = FrameViewCpuPower.Source }, r);
    }

    [Fact]
    public void InvalidValuesStayUnavailable()
    {
        ulong last = 0;
        Assert.Null(FrameViewCpuPower.Combine([], ref last));
        Assert.Null(FrameViewCpuPower.Combine([S(1, double.NaN, 5), S(2, 0, double.PositiveInfinity), S(3, -1, 4), S(4, 0, 5000)], ref last));
    }
}
