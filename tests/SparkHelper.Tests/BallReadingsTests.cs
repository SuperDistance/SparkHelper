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
    public void OnAcTotalIsTheSocSum()
    {
        var r = BallReadings.From(Snap(12.4, 45.1, 0.7, new BatteryReading(true, false, false, 0, 77, 77)));
        Assert.Equal("soc", r.TotalLabel);
        Assert.Equal(58.2, r.TotalW!.Value, 3);
        Assert.Equal((12.4, 45.1), (r.CpuW!.Value, r.GpuW!.Value));
        Assert.Equal(71, r.TempC);
    }

    [Fact]
    public void OnBatteryTotalIsTheMeasuredSystemDraw()
    {
        var r = BallReadings.From(Snap(5, 3, null, new BatteryReading(false, false, true, -14.5, 60, 77)));
        Assert.Equal("total", r.TotalLabel);
        Assert.Equal(14.5, r.TotalW!.Value, 3);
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
