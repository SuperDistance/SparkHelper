using SparkHelper.Core.Config;
using SparkHelper.Core.Diagnostics;
using SparkHelper.Core.Service;
using Xunit;

namespace SparkHelper.Tests;

/// <summary>Pieces behind UI and CLI feedback: the helper's answer to a queued change, its build check, command help.</summary>
public class UiSupportTests
{
    static readonly string[] Commands = ["status", "monitor", "mode", "fan", "sustained", "service", "settings", "stress", "selftest"];

    [Theory]
    [InlineData("staus", "status")]      // two neighbouring letters swapped
    [InlineData("sustaind", "sustained")]
    [InlineData("sus", "sustained")]     // the only command with this prefix
    [InlineData("fna", "fan")]
    [InlineData("MODE", "mode")]
    public void AMistypedCommandGetsTheNearestOne(string typed, string expected) =>
        Assert.Equal(expected, CliText.Suggest(typed, Commands));

    [Theory]
    [InlineData("xyzzy")]
    [InlineData("s")]       // a prefix of five commands: no guess
    [InlineData("")]
    public void NothingIsSuggestedWhenNoCommandIsClose(string typed) =>
        Assert.Null(CliText.Suggest(typed, Commands));

    [Fact]
    public void HelpForOneCommandIsItsLinesAndTheirContinuations()
    {
        const string help = """
        Tool

          spark status                         one-shot sensors
          spark fan [status]                   cooling policy
          spark fan preset                     list presets
                                               second line of the same entry
          spark fancy                          another command
          spark mode [name]                    list profiles
        """;
        var fan = CliText.Section(help, "fan");
        Assert.Equal(3, fan.Count);
        Assert.StartsWith("  spark fan [status]", fan[0]);
        Assert.Contains("second line", fan[2]);
        Assert.Single(CliText.Section(help, "MODE"));
        Assert.Empty(CliText.Section(help, "nope"));
    }

    [Fact]
    public void TheHelpersAnswerIsWhatItLoggedAfterTheRequest()
    {
        string log = Path.Combine(Path.GetTempPath(), $"spark-helper-{Guid.NewGuid():N}.log");
        try
        {
            var asked = DateTime.Now.AddSeconds(-20);
            File.WriteAllLines(log,
            [
                $"{asked.AddMinutes(-5):o} GPU clock cap 2000 MHz: OK",
                $"{asked.AddSeconds(5):o} GPU clock cap removed: OK | Thermal preset Performance: OK",
            ]);
            File.SetLastWriteTime(log, DateTime.Now.AddSeconds(-5));
            Assert.Equal("GPU clock cap removed: OK · Thermal preset Performance: OK", TuningHelper.RunResult(asked, log, readState: false));
            // Nothing newer than the request: no answer yet.
            Assert.Null(TuningHelper.RunResult(DateTime.Now, log, readState: false));
        }
        finally { File.Delete(log); }
    }

    [Fact]
    public void ARunThatChangedNothingAnswersFromTheQuietRunRecord()
    {
        string missing = Path.Combine(Path.GetTempPath(), $"spark-helper-{Guid.NewGuid():N}.log");
        var asked = DateTime.Now.AddSeconds(-10);
        Assert.Equal("GPU cap unchanged · preset unchanged",
            TuningHelper.RunResult(asked, missing, new QuietRunState(asked.AddSeconds(3), "GPU cap unchanged | preset unchanged")));
        Assert.Null(TuningHelper.RunResult(asked, missing, new QuietRunState(asked.AddSeconds(-3), "older run"), readState: false));
    }

    [Fact]
    public void TheHelperIsOutOfDateOnlyWhenBothBuildsAreKnownAndDiffer()
    {
        // No installed helper in the test environment's Program Files copy, or no bundled spark.exe: never "update available".
        Assert.False(TuningHelper.UpdateAvailable(Path.Combine(Path.GetTempPath(), "no-such-spark.exe")));
    }
}
