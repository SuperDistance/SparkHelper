using System.Drawing;
using SparkHelper.App;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sustained;
using Xunit;

namespace SparkHelper.Tests;

/// <summary>The tray app's text and parsing that do not need a window: hotkey, release notes, status lines.</summary>
public class AppTextTests
{
    // ---- CycleHotkey in config.json (RegisterHotKey modifiers: Alt 1, Ctrl 2, Shift 4, Win 8)

    [Theory]
    [InlineData("Ctrl+Alt+Shift+P", 0x7u, 0x50u)]     // the default
    [InlineData("ctrl + shift + f5", 0x6u, 0x74u)]    // any case, spaces around '+'
    [InlineData("Control+Win+Space", 0xAu, 0x20u)]
    [InlineData("Alt+NumPad7", 0x1u, 0x67u)]
    [InlineData("Ctrl+Alt+1", 0x3u, 0x31u)]           // the 1 key on the top row
    [InlineData("Ctrl+Alt+0", 0x3u, 0x30u)]
    [InlineData("F12", 0x0u, 0x7Bu)]                  // no modifier
    [InlineData("Ctrl++Alt+K", 0x3u, 0x4Bu)]          // an empty part is ignored
    public void AHotkeyIsReadAsModifiersAndAVirtualKey(string spec, uint mods, uint vk) =>
        Assert.Equal((mods, vk), MainForm.ParseHotkey(spec));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl+Alt")]          // modifiers only
    [InlineData("Ctrl+Alt+Banana")]   // not a key name
    [InlineData("Ctrl+Alt+12")]       // a number is not a key (Enum.TryParse would give vk 12, Clear)
    [InlineData("Ctrl+-1")]
    [InlineData("Ctrl+0x41")]
    [InlineData("Ctrl+A,B")]
    public void AnUnusableHotkeyIsNone(string? spec) => Assert.Null(MainForm.ParseHotkey(spec));

    // ---- release notes shown in the update window

    [Fact]
    public void ReleaseNotesLoseTheirMarkdownButKeepTheirText()
    {
        const string notes = "## What changed\n\n- **Faster** start, see [the README](https://example.invalid/readme)\n" +
                             "* `spark settings get` reports __live__ values\n  - nested item\n![logo](logo.png)\n### Fixes\nPlain line\n";
        Assert.Equal(
            "What changed\r\n\r\n•  Faster start, see the README\r\n•  spark settings get reports live values\r\n  •  nested item\r\nlogo\r\nFixes\r\nPlain line",
            UpdateForm.Plain(notes));
    }

    [Fact]
    public void ReleaseNotesUseWindowsLineBreaksWithoutDoublingThem() =>
        Assert.Equal("one\r\ntwo\r\n\r\nthree", UpdateForm.Plain("one\r\ntwo\n\r\nthree\r\n"));

    [Theory]
    [InlineData("A 5 * 3 grid and a_b_c name", "A 5 * 3 grid and a_b_c name")]   // lone marks are text
    [InlineData("#42 was fixed", "#42 was fixed")]                               // an issue number, not a heading
    [InlineData("#", "")]                                                        // an empty heading
    [InlineData("-not a list", "-not a list")]
    [InlineData("", "")]
    public void ReleaseNotesLeaveOtherTextAlone(string markdown, string expected) => Assert.Equal(expected, UpdateForm.Plain(markdown));

    // ---- the automatic-writes status line (dashboard and sustained window)

    static readonly SustainedSupport Validated = new(new HpN1xSustainedProvider(), new(CompatibilityLevel.Validated, "test"));
    static SustainedSettings Live => new() { Mode = SustainedMode.Experimental, ExperimentalApproved = true, DryRun = false, KeepAlive = false };

    static (string State, string Detail, Color Color) Summary(SustainedSettings settings, SustainedSupport? support = null,
        params SustainedSample[] samples)
    {
        support ??= Validated;
        var controller = new SustainedController(new FakeReasserter(), () => settings, () => support);
        foreach (var s in samples) controller.Observe(s);
        return SustainedForm.Summary(settings, support.Compatibility, controller);
    }

    static SustainedSample[] Feed(Func<double, SustainedSample> sample, double seconds = 60) =>
        Enumerable.Range(0, (int)(seconds / 2)).Select(i => sample(i * 2)).ToArray();

    [Fact]
    public void MonitorOnlyIsOff() =>
        Assert.Equal(("Off · Monitor only", "Monitoring telemetry.", Theme.Fg), Summary(new SustainedSettings()));

    [Fact]
    public void AnUnsupportedPlatformIsOffWithItsReason()
    {
        var unsupported = Validated with { Compatibility = new(CompatibilityLevel.Unsupported, "not an HP OmniBook X 14") };
        Assert.Equal(("Off · Platform unsupported", "Not an HP OmniBook X 14", Theme.Warn), Summary(Live, unsupported));
    }

    [Fact]
    public void OemPerformanceIsOff() =>
        Assert.Equal("Off · OEM Performance", Summary(new SustainedSettings { Mode = SustainedMode.OemPerformance }).State);

    [Fact]
    public void WithoutApprovalItIsADryRun() =>
        Assert.Equal("Off · Dry run", Summary(new SustainedSettings { Mode = SustainedMode.Experimental, DryRun = false }, null, Feed(t => Fake.S(t, 52))).State);

    [Fact]
    public void WatchingASteadyLoadIsArmedInTheAccentColour()
    {
        var (state, _, color) = Summary(Live, null, Feed(t => Fake.S(t, 52, soc: 75, mhz: 1750)));
        Assert.Equal("On · Armed", state);
        Assert.Equal(Theme.Accent, color);
    }

    [Theory]
    [InlineData(false, 75.0, "Paused · On battery", "On battery: no writes")]
    [InlineData(null, 75.0, "Paused · AC status unknown", "AC status unknown: no writes")]
    [InlineData(true, null, "Paused · No SoC temperature", "SoC temperature unavailable: no writes")]
    public void AWaitNamesWhatItWaitsFor(bool? ac, double? soc, string state, string detail) =>
        Assert.Equal((state, detail, Theme.Warn), Summary(Live, null, Feed(t => Fake.S(t, 52, soc: soc, ac: ac))));

    [Fact]
    public void AHotSocIsAThermalHold()
    {
        var (state, detail, color) = Summary(Live, null, Feed(t => Fake.S(t, 52, soc: 94)));
        Assert.Equal("Paused · Thermal hold", state);
        Assert.StartsWith("Thermal hold: SoC 94 °C", detail);
        Assert.Equal(Theme.Warn, color);
    }

    [Fact]
    public void BeforeTheFirstSampleItIsCheckingConditions() =>
        Assert.Equal(("Paused · Checking conditions", "Starting", Theme.Fg), Summary(Live));

    [Fact]
    public void EveryBottleneckHasItsOwnLabel()
    {
        var labels = Enum.GetValues<Bottleneck>().Select(SustainedForm.Label).ToList();
        Assert.All(Enum.GetValues<Bottleneck>(), b => Assert.NotEqual(b.ToString(), SustainedForm.Label(b)));
        Assert.Equal(labels.Count, labels.Distinct().Count());
    }

    // ---- the one-line result under the profile buttons

    static ProfileApplyStep Step(string setting, ProfileStepStatus status, string message = "") => new(setting, status, message);

    [Fact]
    public void AllStepsAppliedIsOneWord() =>
        Assert.Equal("Profile applied", MainForm.ProfileSummary([Step("overlay", ProfileStepStatus.Applied), Step("cpuMaxAc", ProfileStepStatus.Applied)]));

    [Theory]
    [InlineData(true, false, "Windows settings applied · GPU cap needs helper")]
    [InlineData(false, true, "Windows settings applied · Fan mode needs helper")]
    [InlineData(true, true, "Windows settings applied · GPU cap and fan mode need helper")]
    public void OnlyTheHelperStepsSkippedNamesTheHelper(bool gpu, bool fan, string expected)
    {
        const string why = "Skipped: install the tuning helper to apply this without UAC.";
        var steps = new List<ProfileApplyStep> { Step("overlay", ProfileStepStatus.Applied) };
        if (gpu) steps.Add(Step("gpuMaxClockMHz", ProfileStepStatus.Skipped, why));
        if (fan) steps.Add(Step("fanMode", ProfileStepStatus.Skipped, why));
        Assert.Equal(expected, MainForm.ProfileSummary(steps));
    }

    [Fact]
    public void OtherOutcomesAreCountedWorstFirst()
    {
        Assert.Equal("Profile partially applied · 1 failed, 2 skipped", MainForm.ProfileSummary(
        [
            Step("overlay", ProfileStepStatus.Applied), Step("cpuMaxAc", ProfileStepStatus.Skipped, "no"),
            Step("boostAc", ProfileStepStatus.Failed, "no"), Step("eppAc", ProfileStepStatus.Skipped, "no"),
        ]));
        Assert.Equal("Waiting for tuning helper · 2 queued",
            MainForm.ProfileSummary([Step("gpuMaxClockMHz", ProfileStepStatus.Queued), Step("fanMode", ProfileStepStatus.Queued)]));
        Assert.Equal("Profile apply incomplete · 1 failed, 1 queued",
            MainForm.ProfileSummary([Step("gpuMaxClockMHz", ProfileStepStatus.Queued), Step("overlay", ProfileStepStatus.Failed)]));
    }

    // ---- shared text helpers

    [Fact]
    public void TooltipsWrapAtWordsAndKeepParagraphs()
    {
        string wrapped = Theme.Wrap("one two three four\nfive", 9);
        Assert.Equal(["one two", "three", "four", "five"], wrapped.Split(Environment.NewLine));
        Assert.Equal("averyveryverylongword", Theme.Wrap("averyveryverylongword", 5));   // a long word is never split
    }

    [Theory]
    [InlineData("on battery: no writes", "On battery: no writes")]
    [InlineData("SoC temperature unavailable", "SoC temperature unavailable")]
    [InlineData("éclair", "Éclair")]
    [InlineData("", "")]
    public void AReasonOnItsOwnIsASentence(string reason, string expected) => Assert.Equal(expected, Theme.Sentence(reason));
}
