using SparkHelper.Core.Config;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;
using SparkHelper.Core.Service;
using Xunit;

namespace SparkHelper.Tests;

public class TuningHelperTests
{
    [Theory]
    [InlineData(null, ProfileStepStatus.Queued, 1)]
    [InlineData(true, ProfileStepStatus.Queued, 0)]
    [InlineData(false, ProfileStepStatus.Skipped, 0)]
    public void ValidProfileQueuesAtMostOneHelperRun(bool? gpuAlreadyQueued, ProfileStepStatus desktopStatus, int expectedTriggers)
    {
        var backend = new TestThermalPresets();
        var registry = new ThermalPresetRegistry(backend);
        var config = new AppConfig { Modes = [new() { Name = "Efficient", ThermalPreset = new("fixture", "performance") }] };
        int triggers = 0;

        var desktop = ModeManager.ApplyThermalPreset(registry, config.Find(config.CurrentMode)!.ThermalPreset,
            elevated: false, gpuAlreadyQueued, () => { triggers++; return true; });
        Assert.Equal(desktopStatus, desktop?.Status);
        Assert.Equal(expectedTriggers, triggers);
        Assert.Empty(backend.Writes);
        if (desktopStatus == ProfileStepStatus.Queued)
        {
            var saved = AppConfig.FromJson(config.ToJson());
            var elevated = ModeManager.ApplyThermalPreset(registry, saved.Find(saved.CurrentMode)!.ThermalPreset,
                elevated: true, helperQueued: null, () => throw new InvalidOperationException("unexpected helper request"));
            Assert.Equal(ProfileStepStatus.Applied, elevated?.Status);
            Assert.Equal("performance", Assert.Single(backend.Writes));
        }
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, true)]
    [InlineData(true, null)]
    public void ForeignProfileNeverQueuesOrWritesThermalPreset(bool elevated, bool? gpuAlreadyQueued)
    {
        var local = new TestThermalPresets();
        var registry = new ThermalPresetRegistry(local);
        var foreign = new ThermalPresetSelection("hp", "performance");

        var result = ModeManager.ApplyThermalPreset(registry, foreign, elevated, gpuAlreadyQueued,
            () => throw new InvalidOperationException("unexpected helper request"));

        Assert.Equal(ProfileStepStatus.Skipped, result?.Status);
        Assert.Contains("does not match", result?.Message);
        Assert.Empty(local.Writes);
    }

    [Theory]
    [InlineData(ProfileStepStatus.Applied)]
    [InlineData(ProfileStepStatus.Failed)]
    public void RestoreUsesLocalDefaultAndReportsWriteResult(ProfileStepStatus writeStatus)
    {
        var local = new TestThermalPresets { WriteStatus = writeStatus };
        var registry = new ThermalPresetRegistry(local);

        var result = ModeManager.ApplyThermalPreset(registry, selection: null, elevated: true, helperQueued: null,
            () => throw new InvalidOperationException("unexpected helper request"));

        Assert.Equal(writeStatus, result?.Status);
        Assert.Equal("firmware-managed", Assert.Single(local.Writes));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void UninstallPreservesFilesOutsideTheHelper(bool portableApp, bool unrelatedFile)
    {
        var directory = Directory.CreateTempSubdirectory("SparkHelper-uninstall-").FullName;
        try
        {
            string cli = Path.Combine(directory, "spark.exe");
            string app = Path.Combine(directory, "SparkHelper.exe");
            string notes = Path.Combine(directory, "notes.txt");
            File.WriteAllText(cli, "CLI");
            if (portableApp) File.WriteAllText(app, "tray app");
            if (unrelatedFile) File.WriteAllText(notes, "user notes");

            TuningHelper.RemoveHelperFiles(directory);

            Assert.Equal(portableApp, File.Exists(cli));
            Assert.Equal(portableApp, File.Exists(app));
            Assert.Equal(unrelatedFile, File.Exists(notes));
            Assert.Equal(portableApp || unrelatedFile, Directory.Exists(directory));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
