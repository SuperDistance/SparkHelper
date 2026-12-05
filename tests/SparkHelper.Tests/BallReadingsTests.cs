using SparkHelper.Core.Config;
using SparkHelper.Core.Sensors;
using Xunit;

namespace SparkHelper.Tests;

public class BallReadingsTests
{
    static SensorSnapshot Snap(double? cpuW, double? gpuW, double? npuW, BatteryReading? battery)
    {
        var cpu = new CpuReading(20, 3000, 90, 30, 10) { Power = cpuW is double w ? new CpuPowerReading(w, "CPU cores") : null };
        var gpus = new List<GpuReading>();
        if (gpuW is double g) gpus.Add(new(0, "NVIDIA RTX Spark", false, g, g, 60, 2000, 3003, 90, null, null, 0, 0x4));
        if (npuW is double n) gpus.Add(new(1, "NVIDIA NPU", true, n, n, 55, null, null, 0, null, null, null, null));
        return new(DateTime.Now, cpu, gpus, battery, null, new Dictionary<string, double> { ["TSOC"] = 71 });
    }

    [Fact]
    public void OnAcTotalIsTheMeteredSumAndSaysSo()
    {
        var r = BallReadings.From(Snap(12.4, 45.1, 0.7, new BatteryReading(true, false, false, 0, 77, 77)));
        Assert.Equal("cpu+gpu", r.TotalLabel);
        Assert.Equal(58.2, r.TotalW!.Value, 3);
        Assert.Equal((12.4, 45.1), (r.CpuW!.Value, r.GpuW!.Value));
        Assert.Equal(71, r.TempC);
        Assert.Null(r.UnmeteredW);                       // nothing measures the rest on AC
        Assert.Contains("nothing measures", r.Describe());
    }

    [Fact]
    public void OnBatteryTotalIsTheMeasuredSystemDraw()
    {
        var r = BallReadings.From(Snap(5, 3, null, new BatteryReading(false, false, true, -14.5, 60, 77)));
        Assert.Equal("total", r.TotalLabel);
        Assert.Equal(14.5, r.TotalW!.Value, 3);
    }

    [Fact]
    public void OnBatteryTheGapToCpuGpuNpuIsShownAsNotMetered()
    {
        // Measured 2026-12-05 while Basalt decoded on battery: gauge 45.3 W, GPU 11.0, CPU cores 0.3, NPU 0.8.
        var r = BallReadings.From(Snap(0.3, 11.0, 0.8, new BatteryReading(false, false, true, -45.3, 60, 77)));
        Assert.Equal(12.1, r.MeteredW!.Value, 3);
        Assert.Equal(33.2, r.UnmeteredW!.Value, 3);
        Assert.Contains("Not metered 33 W", r.Describe());
        Assert.Contains("memory", r.Describe());
    }

    [Fact]
    public void UnmeteredNeverGoesNegative()
    {
        // The gauge averages over seconds; a GPU spike can briefly read above it.
        var r = BallReadings.From(Snap(1, 20, 0, new BatteryReading(false, false, true, -15, 60, 77)));
        Assert.Equal(0, r.UnmeteredW);
    }

    [Fact]
    public void MissingCpuWattsLeavesTheAcTotalUnknown()
    {
        var r = BallReadings.From(Snap(null, 30, null, null));
        Assert.Null(r.TotalW);
        Assert.Equal("–", BallReadings.Format(r.TotalW));
        Assert.Equal("30", BallReadings.Format(r.GpuW));
        Assert.Equal("8.4", BallReadings.Format(8.43));
    }

    [Fact]
    public void ViewDefaultsToAllAndRoundTrips()
    {
        Assert.Equal(HoverBallView.All, new AppConfig().HoverBallView);
        var back = AppConfig.FromJson(new AppConfig { HoverBallView = HoverBallView.Cycle }.ToJson());
        Assert.Equal(HoverBallView.Cycle, back.HoverBallView);
    }
}
