using SparkHelper.Core.Config;
using SparkHelper.Core.Fan;
using SparkHelper.Core.Power;
using Xunit;

namespace SparkHelper.Tests;

public class FanTests
{
    [Theory]
    [InlineData(13, "<Data Name='FstSupported'>true</Data><Data Name='Speed'>0</Data>", 0)]
    [InlineData(15, "<Data Name='Control'>3</Data><Data Name='Speed'>2500</Data>", 2500)]
    [InlineData(13, "<Data Name='FstSupported'>false</Data><Data Name='Speed'>0</Data>", null)]
    [InlineData(15, "<Data Name='Control'>3</Data>", null)]
    [InlineData(15, "<Data Name='Speed'>4294967295</Data>", null)]
    [InlineData(14, "<Data Name='Speed'>2500</Data>", null)]
    public void FanEvents_UseOnlyReportedRpm(int id, string data, int? rpm)
    {
        var reading = AcpiFanTrace.Parse($"""
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System><EventID>{id}</EventID><TimeCreated SystemTime="2026-11-22T01:00:00.000Z" /></System>
              <EventData><Data Name="FanBiosName">\_SB.FAN0</Data>{data}</EventData>
            </Event>
            """);
        if (rpm is null) Assert.Null(reading);
        else Assert.Equal(new AcpiFanReading(new DateTimeOffset(2026, 11, 22, 1, 0, 0, TimeSpan.Zero), @"\_SB.FAN0", (uint)rpm.Value), reading);
    }

    [Fact]
    public void ProfileCooling_UsesCapturedDefaultForTheCorrectPowerSource()
    {
        var original = new OriginalSettings { CoolingAc = CoolingPolicy.Passive, CoolingDc = CoolingPolicy.Active };
        Assert.Equal(CoolingPolicy.Active, ModeManager.ResolveCooling(true, CoolingPolicy.Active, original));
        Assert.Equal(CoolingPolicy.Passive, ModeManager.ResolveCooling(true, null, original));
        Assert.Equal(CoolingPolicy.Active, ModeManager.ResolveCooling(false, null, original));
        Assert.Equal(CoolingPolicy.Passive, ModeManager.ResolveCooling(false, null, null));
    }
}
