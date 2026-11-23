using SparkHelper.Core.Power;
using SparkHelper.Core.Sensors;
using Xunit;

namespace SparkHelper.Tests;

public class DisplayGuardTests
{
    static GpuReading G(uint util) => new(0, "NVIDIA RTX Spark", false, 40, 40, 70, 2000, 3003, util, null, null, 0, 0x4);
    static readonly DateTime T0 = new(2026, 11, 22, 16, 0, 0);

    [Fact]
    public void HoldsAfterFiveSecondsOfSustainedLoad()
    {
        using var guard = new DisplayGuard();
        Assert.False(guard.Decide(G(95), T0, true));
        Assert.True(guard.Decide(G(95), T0.AddSeconds(5), true));
    }

    [Fact]
    public void ReleasesAfterAMinuteBelowTheBusyThresholdEvenWithDesktopUtilization()
    {
        var guard = new DisplayGuard();
        Assert.True(guard.Decide(G(95), T0, true) || guard.Decide(G(95), T0.AddSeconds(5), true));
        typeof(DisplayGuard).GetProperty(nameof(DisplayGuard.Holding))!.SetValue(guard, true);   // as if the request was set
        Assert.True(guard.Decide(G(13), T0.AddSeconds(10), true));     // desktop-level utilization: still within a minute
        Assert.True(guard.Decide(G(13), T0.AddSeconds(69), true));
        Assert.False(guard.Decide(G(13), T0.AddSeconds(70), true));    // 60 s below the busy threshold
    }

    [Fact]
    public void DisabledOrNoGpuNeverHolds()
    {
        using var guard = new DisplayGuard();
        Assert.False(guard.Decide(G(95), T0, false));
        Assert.False(guard.Decide(G(95), T0.AddSeconds(30), false));
        Assert.False(guard.Decide(null, T0.AddSeconds(31), true));
    }

    [Fact]
    public void ShortSpikesDoNotHold()
    {
        using var guard = new DisplayGuard();
        Assert.False(guard.Decide(G(95), T0, true));
        Assert.False(guard.Decide(G(2), T0.AddSeconds(3), true));
        Assert.False(guard.Decide(G(95), T0.AddSeconds(4), true));
        Assert.False(guard.Decide(G(95), T0.AddSeconds(8), true));    // busy only 4 s so far
    }
}
