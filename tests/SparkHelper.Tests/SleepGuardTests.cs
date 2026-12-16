using SparkHelper.Core.Config;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sensors;
using Xunit;

namespace SparkHelper.Tests;

public class SleepGuardTests
{
    static readonly DateTime T0 = new(2026, 11, 24, 21, 0, 0);
    static GpuReading G(uint util) => new(0, "NVIDIA RTX Spark", false, 20, 20, 70, 1200, 3003, util, null, null, 0, 0x4);

    [Fact]
    public void EngagesAfterFiveBusySecondsOnAcOnly()
    {
        var s = new SleepGuard();
        Assert.False(s.Decide(G(94), true, T0, true));
        Assert.True(s.Decide(G(94), true, T0.AddSeconds(5), true));
        var b = new SleepGuard();
        Assert.False(b.Decide(G(94), false, T0, true));
        Assert.False(b.Decide(G(94), false, T0.AddSeconds(30), true));   // battery: never
        Assert.False(b.Decide(G(94), null, T0.AddSeconds(60), true));    // unknown power source: never
    }

    [Fact]
    public void DisabledNeverEngages() => Assert.False(new SleepGuard().Decide(G(99), true, T0.AddMinutes(5), false));

    [Fact]
    public void DefaultsOffAndRoundTrips()
    {
        Assert.False(new AppConfig().NoSleepOnGpuBusy);
        Assert.Null(new AppConfig().SleepGuardRestore);
        var back = AppConfig.FromJson(new AppConfig { NoSleepOnGpuBusy = true, SleepGuardRestore = new(1, 1, T0) }.ToJson());
        Assert.True(back.NoSleepOnGpuBusy);
        Assert.Equal(1u, back.SleepGuardRestore!.PowerButtonAc);
    }
}
