using SparkHelper.Core.Diagnostics;
using SparkHelper.Core.NvApp;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sensors;
using SparkHelper.Core.Tuning;
using Xunit;

namespace SparkHelper.Tests;

public class ParserTests
{
    [Theory]
    [InlineData("http://127.0.0.1:8000/mcp", true)]
    [InlineData("http://[::1]:8000/mcp", true)]
    [InlineData("https://localhost/mcp", true)]
    [InlineData("https://example.org/mcp", false)]
    [InlineData("file://localhost/share", false)]
    [InlineData("bad address", false)]
    public void NvidiaAppEndpointMustUseLoopbackHttp(string address, bool allowed) =>
        Assert.Equal(allowed, NvAppClient.LocalEndpoint(address) is not null);

    // Captured from the NVIDIA app (11.0.9.588) console.log on an RTX Spark laptop.
    const string RealLog =
        "2026-11-21 18:51:19.405 INFO  nvapp/GpuMemoryAllocationService  GPU Memory Allocation info received {\n" +
        "\t\"currentAllocation\": 64000,\n\t\"activeAllocation\": 64000,\n\t\"minAllocation\": 4096,\n\t\"maxAllocation\": 98304,\n" +
        "\t\"defaultAllocation\": 64000,\n\t\"stepAllocation\": 512,\n\t\"restoreAvailable\": false,\n\t\"restorePending\": false,\n" +
        "\t\"totalSystemMemoryGB\": 128,\n\t\"intelligentCarveoutSupported\": true,\n\t\"currentIntelligentCarveoutEnabled\": true,\n" +
        "\t\"activeIntelligentCarveoutEnabled\": true\n} \n2026-11-21 18:51:19.405 INFO  telemetryService  Sending event PluginAPIStatus \n";

    [Fact]
    public void ParsesRealNvidiaAppEntry()
    {
        var i = NvAppAllocationLog.Parse(RealLog);
        Assert.NotNull(i);
        Assert.Equal((64000, 64000, 4096, 98304, 512), (i!.ActiveMiB, i.CurrentMiB, i.MinMiB, i.MaxMiB, i.StepMiB));
        Assert.True(i.IntelligentCarveoutActive);
        Assert.False(i.RestartPending);
        Assert.Equal(new DateTime(2026, 11, 21, 18, 51, 19, 405), i.LoggedAt);
        Assert.Equal(185, i.Options().Count());
    }

    [Fact]
    public void UsesNewestEntryAndToleratesBracesInStrings()
    {
        string log = RealLog + "2026-11-21 19:00:00.000 INFO  x  GPU Memory Allocation info received {\"activeAllocation\":1,\"currentAllocation\":2,\"note\":\"} {\",\"stepAllocation\":1}\n";
        var i = NvAppAllocationLog.Parse(log);
        Assert.Equal((1, 2), (i!.ActiveMiB, i.CurrentMiB));
        Assert.True(i.RestartPending);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no allocation here")]
    [InlineData("GPU Memory Allocation info received {broken json")]
    public void InvalidOrMissing_ReturnsNull(string log) => Assert.Null(NvAppAllocationLog.Parse(log));

    [Fact]
    public void WrappedShapeIsAccepted() =>
        Assert.Equal(7, NvAppAllocationLog.Parse("GPU Memory Allocation info received {\"gpuMemoryAllocationInfo\":{\"activeAllocation\":7,\"stepAllocation\":1}}")!.ActiveMiB);

    [Theory]
    [InlineData(0UL, "none")]
    [InlineData(0x4UL, "SwPowerCap")]
    [InlineData(0x404UL, "SwPowerCap,Reliability")]
    [InlineData(0x10000UL, "0x10000")]
    public void ClockEventReasons(ulong bits, string expected) => Assert.Equal(expected, ClockEvents.Describe(bits));

    [Theory]
    [InlineData(0, "OK")]
    [InlineData(3, "not supported by this GPU/driver")]
    [InlineData(4, "needs administrator rights")]
    [InlineData(GpuTuning.TimedOut, "driver did not respond (GPU waking from power-gating?)")]
    public void GpuTuningDescriptions(int rc, string expected) => Assert.Equal(expected, GpuTuning.Describe(rc));

    [Theory]
    [InlineData("1a8", "0x1a8 dxgkrnl black screen")]
    [InlineData("1B8", "0x1B8 display miniport black screen")]
    [InlineData("abc", "0xabc")]
    public void LiveDumpCodes(string code, string expected) => Assert.Equal(expected, EventReport.Describe(code));

    [Theory]
    [InlineData("silent", PowerOverlay.Efficiency)]
    [InlineData("Performance", PowerOverlay.Performance)]
    [InlineData("anything", PowerOverlay.Balanced)]
    public void OverlayNames(string name, PowerOverlay expected) => Assert.Equal(expected, PowerControl.ParseOverlay(name));

    [Fact]
    public void BatteryHealthPercent()
    {
        Assert.Equal(96.9, new BatteryHealth("LION", 80.0, 77.547, 1).HealthPct, 1);
        Assert.Equal(100, new BatteryHealth("LION", 50, 55, 0).HealthPct);   // capped
        Assert.Equal(0, new BatteryHealth("LION", 0, 10, 0).HealthPct);
    }

    [Fact]
    public void BatteryReading_SystemDrawOnlyWhileDischarging()
    {
        Assert.Equal(12.5, new BatteryReading(false, false, true, -12.5, 50, 77).SystemDrawW);
        Assert.Null(new BatteryReading(true, true, false, 17, 50, 77).SystemDrawW);
    }
}
