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
        foreach (var kind in new[] { LoadKind.Idle, LoadKind.Cpu, LoadKind.Gpu, LoadKind.Both, LoadKind.GpuMemory })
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

    [Theory]
    [InlineData("gpumem")]
    [InlineData("GPU-Mem")]
    [InlineData("memory")]
    public void Parse_KnowsTheMemoryLoad(string word) => Assert.Equal(LoadKind.GpuMemory, LoadTest.Parse(word));

    [Fact]
    public void UsesGpu_IsTrueForBothGpuLoads()
    {
        Assert.True(LoadTest.UsesGpu(LoadKind.Gpu));
        Assert.True(LoadTest.UsesGpu(LoadKind.Both));
        Assert.True(LoadTest.UsesGpu(LoadKind.GpuMemory));
        Assert.False(LoadTest.UsesGpu(LoadKind.Cpu));
        Assert.False(LoadTest.UsesGpu(LoadKind.Idle));
    }

    [Fact]
    public void Result_ReportsMemoryTrafficForTheMemoryLoad()
    {
        string line = LoadTest.Result(LoadKind.GpuMemory, 30, [Snapshot(18, 1450, 70)], null, 123.4);
        Assert.Equal("GPU memory, 30 s: CPU n/a, GPU 18.0 W at 1450 MHz, SoC peak 70 C, GPU memory 123 GB/s", line);
    }

    [Fact]
    public void Result_LeavesTheLaggingStartOutOfSystemDraw()
    {
        // The battery's rate still shows the idle draw for the first seconds of a run.
        var samples = Enumerable.Range(0, 30).Select(i => Snapshot(20, 1450, 70, systemW: i < 10 ? 20 : 60)).ToList();
        Assert.Contains("system 60.0 W", LoadTest.Result(LoadKind.Gpu, 30, samples, null, 50));
        // A short run keeps everything it has.
        Assert.Contains("system 40.0 W", LoadTest.Result(LoadKind.Gpu, 4, [Snapshot(20, 1450, 70, systemW: 20), Snapshot(20, 1450, 70, systemW: 60)], null, 50));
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
