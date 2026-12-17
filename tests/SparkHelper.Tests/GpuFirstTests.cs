using SparkHelper.Core.Config;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sensors;
using Xunit;

namespace SparkHelper.Tests;

public class GpuFirstTests
{
    static readonly DateTime T0 = new(2026, 12, 17, 9, 0, 0);
    static GpuReading G(uint util) => new(0, "NVIDIA RTX Spark", false, 20, 20, 70, 1200, 3003, util, null, null, 0, 0x4);

    [Fact]
    public void EngagesAfterTenBusySecondsOnAnyPowerSource()
    {
        var f = new GpuFirst();
        Assert.False(f.Decide(G(94), T0, true));
        Assert.False(f.Decide(G(94), T0.AddSeconds(9), true));
        Assert.True(f.Decide(G(94), T0.AddSeconds(10), true));
        Assert.False(new GpuFirst().Decide(G(39), T0.AddMinutes(5), true));   // below the busy threshold
    }

    [Fact]
    public void ShortBusyBurstsDoNotEngage()
    {
        var f = new GpuFirst();
        Assert.False(f.Decide(G(90), T0, true));
        Assert.False(f.Decide(G(5), T0.AddSeconds(8), true));    // idle resets the busy timer
        Assert.False(f.Decide(G(90), T0.AddSeconds(9), true));
        Assert.False(f.Decide(G(90), T0.AddSeconds(18), true));
        Assert.True(f.Decide(G(90), T0.AddSeconds(19), true));
    }

    [Fact]
    public void DisabledOrNoGpuNeverEngages()
    {
        Assert.False(new GpuFirst().Decide(G(99), T0.AddMinutes(5), false));
        Assert.False(new GpuFirst().Decide(null, T0.AddMinutes(5), true));
    }

    [Fact]
    public void SnapshotKeepsEarlierValuesWhereTheSettingStillReads100()
    {
        var first = GpuFirst.Snapshot(30, 60, 30, 60, null, T0);
        Assert.Equal((30u, 60u, 30u, 60u), (first.EAc!.Value, first.EDc!.Value, first.PAc!.Value, first.PDc!.Value));
        // A profile that wrote new values: those are kept. One that did not get through (still 100): the earlier value.
        var again = GpuFirst.Snapshot(10, 100, 10, 100, first, T0.AddMinutes(1));
        Assert.Equal((10u, 60u, 10u, 60u), (again.EAc!.Value, again.EDc!.Value, again.PAc!.Value, again.PDc!.Value));
        // A profile whose own value is 100 (Battery Saver on battery) with nothing earlier: 100 is what comes back.
        Assert.Equal(100u, GpuFirst.Snapshot(80, 100, 80, 100, null, T0).EDc);
    }

    [Fact]
    public void RestoresOnlyValuesThatStillRead100()
    {
        var saved = new GpuFirstRestore(30, 60, 30, 100, T0);
        var current = new Dictionary<(bool, bool), uint?> { [(true, false)] = 100, [(false, false)] = 45, [(true, true)] = 100, [(false, true)] = 100 };
        var plan = GpuFirst.Plan(saved, (ac, p) => current[(ac, p)]).ToList();
        // AC values go back; the DC E-core value was changed meanwhile and is kept; the DC P-core value was 100 anyway.
        Assert.Equal([(true, false, 30u), (true, true, 30u)], plan);
    }

    [Fact]
    public void DefaultsOffAndRoundTrips()
    {
        Assert.False(new AppConfig().GpuFirst);
        Assert.Null(new AppConfig().GpuFirstRestore);
        var back = AppConfig.FromJson(new AppConfig { GpuFirst = true, GpuFirstRestore = new(30, 60, null, 60, T0) }.ToJson());
        Assert.True(back.GpuFirst);
        Assert.Equal(30u, back.GpuFirstRestore!.EAc);
        Assert.Null(back.GpuFirstRestore.PAc);
    }
}
