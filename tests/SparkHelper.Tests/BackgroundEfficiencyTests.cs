using SparkHelper.Core.Config;
using SparkHelper.Core.Power;
using Xunit;

namespace SparkHelper.Tests;

public class BackgroundEfficiencyTests
{
    [Theory]
    [InlineData("OneDrive", "OneDrive", true)]
    [InlineData("onedrive", "OneDrive.exe", true)]
    [InlineData("OneDrive.Sync.Service", "OneDrive", false)]
    [InlineData("OneDrive.Sync.Service", "OneDrive*", true)]
    [InlineData("ManicTimeClient", "ManicTime", false)]
    [InlineData("explorer", "OneDrive*", false)]
    public void NamesMatchExactlyOrByPrefix(string process, string rule, bool want) =>
        Assert.Equal(want, BackgroundEfficiency.Matches(process, new[] { rule }));

    [Fact]
    public void OffByDefaultAndRoundTrips()
    {
        Assert.Empty(new AppConfig().EfficiencyApps);
        var back = AppConfig.FromJson(new AppConfig { EfficiencyApps = { "OneDrive", "ManicTime" } }.ToJson());
        Assert.Equal(new[] { "OneDrive", "ManicTime" }, back.EfficiencyApps);
    }

    [Fact]
    public void EmptyListTouchesNothing() => Assert.Empty(BackgroundEfficiency.Apply(Array.Empty<string>()).Applied);
}
