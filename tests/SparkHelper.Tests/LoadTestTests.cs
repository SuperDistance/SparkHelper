using SparkHelper.Core.Diagnostics;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sensors;
using Xunit;

namespace SparkHelper.Tests;

public class LoadTestTests
{
    [Theory]
    [InlineData("cpu", LoadKind.Cpu)]
    [InlineData("GPU", LoadKind.Gpu)]
    [InlineData("both", LoadKind.Both)]
    [InlineData("cpu+gpu", LoadKind.Both)]
    [InlineData(" all ", LoadKind.Both)]
    public void Parse_AcceptsTheKinds(string word, LoadKind kind) => Assert.Equal(kind, LoadTest.Parse(word));

    [Theory]
    [InlineData("")]
    [InlineData("npu")]
    [InlineData(null)]
    public void Parse_RejectsAnythingElse(string? word) => Assert.Null(LoadTest.Parse(word));

    [Fact]
    public void Word_RoundTripsThroughParse()
    {
        foreach (var kind in new[] { LoadKind.Idle, LoadKind.Cpu, LoadKind.Gpu, LoadKind.Both })
            Assert.Equal(kind, LoadTest.Parse(LoadTest.Word(kind)));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(300, 300)]
    [InlineData(999999, 3600)]
    public void Seconds_AreClamped(int asked, int used) => Assert.Equal(used, LoadTest.ClampSeconds(asked));

    static SensorSnapshot Snapshot(double gpuW, uint mhz, double socC, double? systemW = null) => new(
        DateTime.Now, new CpuReading(100, 3000, 100, 100, 100),
        [new GpuReading(0, "GPU", false, gpuW, gpuW, 70, mhz, 2200, 96, null, null, 0, 0)],
        systemW is double w ? new BatteryReading(false, false, true, -w, 40, 60) : null,
        null, new Dictionary<string, double> { ["TSOC"] = socC });

    [Fact]
    public void Result_AveragesPowerAndClockAndKeepsThePeakTemperature()
    {
        string line = LoadTest.Result(LoadKind.Gpu, 20, [Snapshot(40, 2000, 80), Snapshot(50, 2200, 95)], null, 99.44);
        Assert.Equal("GPU only, 20 s: CPU n/a, GPU 45.0 W at 2100 MHz, SoC peak 95 C, GPU 99.4 G it/s", line);
    }

    [Fact]
    public void Result_AddsSystemDrawOnBatteryAndCpuThroughput()
    {
        string line = LoadTest.Result(LoadKind.Both, 60, [Snapshot(20, 1500, 85, systemW: 70)], 550.4, 75);
        Assert.Contains("system 70.0 W", line);
        Assert.Contains("CPU 550 M it/s", line);
        Assert.StartsWith("CPU + GPU, 60 s:", line);
    }

    [Fact]
    public void SelfEfficiency_CanBeSetAndCleared()
    {
        // The test host is a normal process of ours: Windows accepts both calls.
        Assert.True(SelfEfficiency.Set(true));
        Assert.True(SelfEfficiency.Efficient);
        Assert.True(SelfEfficiency.Set(false));
        Assert.False(SelfEfficiency.Efficient);
    }
}
