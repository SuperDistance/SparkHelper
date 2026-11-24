using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Sensors;
using Xunit;

namespace SparkHelper.Tests;

public class GpuClampCheckTests
{
    static GpuReading Gpu(uint util, int pstate, uint mhz, double w = 7, ulong reasons = 0x400) =>
        new(0, "NVIDIA RTX Spark", false, w, w, 60, mhz, 3003, util, null, null, pstate, reasons);

    static readonly ModeProfile Perf = new() { Name = "Performance", GpuMaxClockMHz = 0, FanMode = FirmwareThermal.Cool };

    [Fact]
    public void ReportsOnceAfterTenSecondsAndNamesThePowerLimitedFanMode()
    {
        var hp = new HpThermalPresets(() => true, () => null, _ => throw new InvalidOperationException("Diagnostics must never write."));
        var check = new GpuClampCheck(new ThermalPresetRegistry(hp));
        var t0 = new DateTime(2026, 11, 22, 15, 0, 0);
        Assert.Null(check.Observe(Gpu(96, 8, 790), Perf, t0));
        Assert.Null(check.Observe(Gpu(96, 8, 800), Perf, t0.AddSeconds(9)));
        var msg = check.Observe(Gpu(96, 8, 800), Perf, t0.AddSeconds(10));
        Assert.NotNull(msg);
        Assert.Contains("Cool", msg);
        Assert.Contains(HpThermalProfile.PowerLimitWarning, msg);
        Assert.Null(check.Observe(Gpu(96, 8, 800), Perf, t0.AddSeconds(20)));       // once per episode
        Assert.Null(check.Observe(Gpu(96, 0, 2200, 50, 0x4), Perf, t0.AddSeconds(22)));  // released
        Assert.Null(check.Observe(Gpu(96, 8, 800), Perf, t0.AddSeconds(23)));
        Assert.NotNull(check.Observe(Gpu(96, 8, 800), Perf, t0.AddSeconds(33)));    // new episode
    }

    [Theory]
    [InlineData(10u, 8, 800u)]     // idle P8 is normal
    [InlineData(96u, 0, 2200u)]    // full clocks
    [InlineData(96u, 4, 1600u)]    // P4 under thermal/power limits is not the clamp
    public void NormalStatesAreNotClamps(uint util, int pstate, uint mhz) =>
        Assert.False(GpuClampCheck.LooksClamped(Gpu(util, pstate, mhz), Perf));

    [Fact]
    public void ALowConfiguredCapIsNotReported()
    {
        var saver = new ModeProfile { Name = "Battery Saver", GpuMaxClockMHz = 900 };
        Assert.False(GpuClampCheck.LooksClamped(Gpu(96, 8, 850), saver));
    }

    [Fact]
    public void WithoutPowerLimitedFanModeTheFirmwareReasonIsNamed()
    {
        var adaptive = new ModeProfile { Name = "Performance", GpuMaxClockMHz = 0 };
        Assert.Contains("0x400", GpuClampCheck.Explain(Gpu(96, 8, 800), adaptive));
    }

    [Fact]
    public void CoolAndQuietAreMarkedPowerLimited()
    {
        Assert.True(HpThermalProfile.LimitsPower(FirmwareThermal.Cool));
        Assert.True(HpThermalProfile.LimitsPower(FirmwareThermal.Quiet));
        Assert.False(HpThermalProfile.LimitsPower(FirmwareThermal.Performance));
        Assert.False(HpThermalProfile.LimitsPower(null));
        Assert.Contains("limits power", HpThermalProfile.Label(FirmwareThermal.Cool));
    }
}
