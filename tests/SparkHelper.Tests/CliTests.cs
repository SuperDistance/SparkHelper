using SparkHelper.Cli;
using SparkHelper.Core.Diagnostics;
using SparkHelper.Core.Sustained;
using Xunit;

namespace SparkHelper.Tests;

/// <summary>`spark sustained replay` reads what the recorder wrote.</summary>
public class ReplayCsvTests
{
    static List<SustainedSample> Read(params string[] lines)
    {
        string path = Path.Combine(Path.GetTempPath(), $"spark-replay-{Guid.NewGuid():N}.csv");
        try
        {
            File.WriteAllLines(path, lines);
            return SustainedCommand.ReadCsv(path);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ARecordedRowReadsBackAsTheSampleThatWasWritten()
    {
        var written = Fake.S(0, 52.25, reasons: 0x400, soc: 81.4, util: 97, mhz: 1750, pstate: 2) with
        {
            NpuW = 0.5, BatteryTempC = 38, ProviderId = "test-oem", BatteryChargeW = 35.4, BatteryDischargeW = 0, BatteryMwh = 51234,
        };
        var read = Assert.Single(Read(SustainedRecorder.CsvHeader, SustainedRecorder.Row(written, Bottleneck.PlatformLimit, ControllerState.Armed)));

        Assert.Equal(written.Time, read.Time);
        Assert.True(read.OnAc);
        Assert.Equal((52.25, 1750u, 97u, 70u, 2), (read.GpuW, read.GpuMhz, read.GpuUtil, read.GpuTempC, read.PState));
        Assert.Equal(0x400ul, read.Reasons);
        Assert.Equal((10.0, 0.5), (read.CpuW, read.NpuW));
        Assert.Equal(81.4, read.SocTempC);
        Assert.Equal("recorded", read.SocTempSource);
        Assert.Equal((38.0, 35.4, 0.0, 51234.0), (read.BatteryTempC, read.BatteryChargeW, read.BatteryDischargeW, read.BatteryMwh));
        Assert.Equal("test-oem", read.ProviderId);
    }

    [Fact]
    public void EmptyFieldsStayUnavailable()
    {
        var written = Fake.S(0, 20, soc: null, ac: null) with { CpuW = null, GpuUtil = null, Reasons = null, ProviderId = null };
        var read = Assert.Single(Read(SustainedRecorder.CsvHeader, SustainedRecorder.Row(written)));
        Assert.Null(read.OnAc);
        Assert.Null(read.CpuW);
        Assert.Null(read.GpuUtil);
        Assert.Null(read.Reasons);
        Assert.Null(read.SocTempC);
        Assert.Null(read.SocTempSource);
        Assert.Null(read.BatteryMwh);
        Assert.Null(read.ProviderId);   // the column exists and is empty: monitor-only, not HP
    }

    [Fact]
    public void ColumnsAreFoundByNameAndOlderRecordingsAreHpN1x()
    {
        // An older recorder: fewer columns, in another order, no provider column.
        var read = Read("gpu_w, time ,ac,reasons,soc_c", "41.5,2026-11-23T12:00:00,0,0x4,77.0", "12,2026-11-23T12:00:02,1,,");
        Assert.Equal(2, read.Count);
        Assert.Equal((41.5, false, 0x4ul, 77.0), (read[0].GpuW, read[0].OnAc, read[0].Reasons, read[0].SocTempC));
        Assert.Equal(new DateTime(2026, 11, 23, 12, 0, 2), read[1].Time);
        Assert.All(read, s => Assert.Equal(HpN1xSustainedProvider.ProviderId, s.ProviderId));
        Assert.All(read, s => Assert.Null(s.BatteryChargeW));
        Assert.All(read, s => Assert.Null(s.GpuMhz));
    }

    [Fact]
    public void UtcTimesAreShownAsLocalTime()
    {
        var utc = new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Utc);
        var read = Assert.Single(Read("time,gpu_w", "2026-11-23T12:00:00.0000000Z,5"));
        Assert.Equal(utc.ToLocalTime(), read.Time);
        Assert.Equal(DateTimeKind.Local, read.Time.Kind);
    }

    [Fact]
    public void RowsWithoutAReadableTimeAreSkipped()
    {
        var read = Read("time,gpu_w", "", "not a time,5", ",6", "2026-11-23T12:00:00,7");
        Assert.Equal(7.0, Assert.Single(read).GpuW);
    }

    [Fact]
    public void AHeaderOnlyOrEmptyFileHasNoSamples()
    {
        Assert.Empty(Read(SustainedRecorder.CsvHeader));
        Assert.Empty(Read());   // used to throw IndexOutOfRangeException ("error: Index was outside the bounds of the array")
    }
}

/// <summary>`spark help`: every command it names can be asked about on its own.</summary>
public class CliHelpTests
{
    [Fact]
    public void EveryListedCommandHasItsOwnHelpLines()
    {
        string help = CliHelp.Text();
        // "profile" is shown as an alias on the mode line; Program maps it to "mode" before looking up help.
        foreach (string command in CliHelp.Commands.Where(c => c != "profile"))
            Assert.True(CliText.Section(help, command).Count > 0, $"'spark help {command}' has no lines");
        Assert.Contains("alias: spark profile", CliText.Section(help, "mode")[0]);
    }

    [Fact]
    public void EveryCommandInTheHelpIsListed()
    {
        var named = CliHelp.Text().Split('\n')
            .Select(line => line.TrimStart())
            .Where(line => line.StartsWith("spark ", StringComparison.Ordinal))
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1].TrimEnd(','))
            .Where(word => !word.StartsWith('-'))
            .Distinct();
        Assert.Empty(named.Except(CliHelp.Commands));
        Assert.DoesNotContain("apply-tuning", CliHelp.Commands);   // run by the scheduled task, not by people
    }

    [Theory]
    [InlineData("staus", "Unknown command 'staus'. Did you mean 'spark status'? Run 'spark help' for the list of commands.")]
    [InlineData("undervlot", "Unknown command 'undervlot'. Did you mean 'spark undervolt'? Run 'spark help' for the list of commands.")]
    [InlineData("xyzzy", "Unknown command 'xyzzy'. Run 'spark help' for the list of commands.")]
    public void AnUnknownCommandGetsOneLineWithTheNearestCommand(string typed, string expected) =>
        Assert.Equal(expected, CliHelp.UnknownCommand(typed));
}
