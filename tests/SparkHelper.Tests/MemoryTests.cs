using SparkHelper.Core.Memory;
using SparkHelper.Core.NvApp;
using Xunit;

namespace SparkHelper.Tests;

public class MemoryTests
{
    // Real values from an HP OmniBook X 14 (N1X, 128 GB): DXGI 62.5 GiB dedicated, 63.9 GB visible to Windows.
    static readonly MemoryReport Laptop = new(128, 63.9, 40, 62.5, 1, 47.9, null, null, null, null);
    static readonly GpuAllocationInfo Firmware = new(DateTime.Now, 64000, 64000, 4096, 98304, 64000, 512, false, false, 128, true, true, true);

    [Fact]
    public void NvidiaSplitRule_MatchesDxgiOnRealHardware()
    {
        var p = UnifiedMemory.Project(128, 62.5, 1.6);
        Assert.Equal(47.9, p.SharedGB, 1);
        Assert.Equal(16.0, p.CpuOnlyGB, 1);
    }

    [Theory]
    [InlineData(32, 0.5)]   // post-carveout 32: nominal 16 = 50 % floor
    [InlineData(100, 0.8)]  // nominal 84 > 80 % ceiling
    public void SharedMemory_IsClampedBetween50And80Percent(double post, double fraction)
    {
        var p = UnifiedMemory.Project(post + 10, 10, 0);
        Assert.Equal(post * fraction, p.SharedGB, 3);
    }

    [Fact]
    public void FirmwareReserved_IsInstalledMinusCarveoutMinusVisible() => Assert.Equal(1.6, Laptop.FirmwareReservedGB, 1);

    [Fact]
    public void Planner_SizesForTheWorkloadNotTheCurrentSplit()
    {
        // 62.5 GB is set and would hold a 48 GB workload, but the plan is 48 GB: the rest goes back to Windows.
        var plan = MemoryPlanner.Plan(Laptop, Firmware, 48);
        Assert.Equal(49152, plan.RecommendedMiB);
        Assert.True(plan.Fits);
        Assert.False(plan.IsCurrent);
        Assert.Contains(plan.Notes, n => n.StartsWith("Your current 62.5 GB also holds this workload"));
        Assert.Contains(plan.Notes, n => n.StartsWith("Set 49152 MiB"));
    }

    [Fact]
    public void Planner_SaysWhenTheCurrentSplitIsTheRecommendedOne()
    {
        var plan = MemoryPlanner.Plan(Laptop, Firmware with { ActiveMiB = 49152, CurrentMiB = 49152 }, 48);
        Assert.True(plan.IsCurrent);
        Assert.Contains(plan.Notes, n => n.Contains("no change needed"));
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("Set "));
    }

    [Fact]
    public void Planner_SaysHowFarTheCurrentSplitFallsShort()
    {
        var plan = MemoryPlanner.Plan(Laptop, Firmware with { ActiveMiB = 16384, CurrentMiB = 16384 }, 48);
        Assert.Equal(49152, plan.RecommendedMiB);
        Assert.Contains(plan.Notes, n => n.StartsWith("Your current 16 GB is 32 GB short"));
    }

    [Theory]
    [InlineData(16, 8)]
    [InlineData(24, 12)]
    [InlineData(32, 16)]
    [InlineData(48, 20)]
    [InlineData(64, 24)]
    [InlineData(96, 28)]
    [InlineData(128, 32)]
    [InlineData(256, 32)]
    public void Gaming_ScalesWithInstalledMemory(double installedGB, double gpuGB) =>
        Assert.Equal(gpuGB, MemoryPlanner.GamingGB(installedGB));

    [Theory]
    [InlineData(16, 6)]
    [InlineData(32, 12)]
    [InlineData(64, 16)]
    [InlineData(128, 16)]
    public void WindowsReserve_ScalesWithInstalledMemory(double installedGB, double reserveGB) =>
        Assert.Equal(reserveGB, MemoryPlanner.DefaultOsReserveGB(installedGB));

    [Theory]
    [InlineData(32, 16)]
    [InlineData(64, 24)]
    [InlineData(128, 32)]
    public void GamingPreset_FitsOnEverySize(double installedGB, double gpuGB)
    {
        // Half of the installed memory is set, as the firmware default does, on a machine of each size.
        var machine = new MemoryReport(installedGB, installedGB / 2 - 1.6, 8, installedGB / 2, 1, null, null, null, null, null);
        var gaming = MemoryPlanner.Presets.Single(p => p.Id == "gaming");
        var plan = MemoryPlanner.Plan(machine, AllocationStore.Estimate(machine), gaming.GpuGBFor(installedGB));
        Assert.True(plan.Fits);
        Assert.Equal(gpuGB, plan.Split.CarveoutGB);
        Assert.True(plan.Split.OsVisibleGB >= plan.MinOsGB);
        Assert.DoesNotContain(plan.Notes, n => n.StartsWith("Windows will have under"));
    }

    [Fact]
    public void FixedWorkloads_DoNotScale()
    {
        var llm = MemoryPlanner.Presets.Single(p => p.Id == "llm-70b");
        Assert.Equal(llm.GpuGBFor(32), llm.GpuGBFor(128));
        Assert.Equal(4, MemoryPlanner.Presets.Single(p => p.Id == "desktop").GpuGBFor(32));
        Assert.Equal(8, MemoryPlanner.Presets.Single(p => p.Id == "desktop").GpuGBFor(128));
    }

    [Fact]
    public void Planner_PicksSmallestFirmwareStepThatFits()
    {
        var plan = MemoryPlanner.Plan(Laptop, Firmware, 70);
        Assert.Equal(71680, plan.RecommendedMiB);
        Assert.True(plan.Fits);
        Assert.Equal(0, (plan.RecommendedMiB - Firmware.MinMiB) % Firmware.StepMiB);
    }

    [Fact]
    public void Planner_MaxPresetStopsAtOsMinimum()
    {
        var plan = MemoryPlanner.Plan(Laptop, Firmware, 1000, minOsGB: 16);
        Assert.False(plan.Fits);
        Assert.Equal(98304, plan.RecommendedMiB);
        Assert.True(plan.Split.OsVisibleGB >= 16);
    }

    [Fact]
    public void Planner_RespectsLargerOsReservation()
    {
        var plan = MemoryPlanner.Plan(Laptop, Firmware, 1000, minOsGB: 48);
        Assert.True(plan.Split.OsVisibleGB >= 48);
    }

    [Theory]
    [InlineData(70, 4, 8, 39.5)]
    [InlineData(8, 4, 8, 5.4)]
    [InlineData(120, 4, 32, 70.0)]
    public void LlmEstimate(double paramsB, double bits, double ctxK, double expected) =>
        Assert.Equal(expected, MemoryPlanner.EstimateLlmGB(paramsB, bits, ctxK), 1);

    [Fact]
    public void Estimate_For128GB_MatchesMeasuredFirmwareLimits()
    {
        var e = AllocationStore.Estimate(Laptop);
        Assert.Equal((4096, 98304, 512, 64000), (e.MinMiB, e.MaxMiB, e.StepMiB, e.DefaultMiB));
    }

    [Fact]
    public void Reconcile_ToleratesDriverReservation()
    {
        // DXGI reports carve-out minus 14 MiB: 63986 MiB must still count as 64000 active.
        var m = Laptop with { CarveoutGB = 63986 / 1024.0 };
        Assert.Equal(64000, AllocationStore.Reconcile(Firmware, m).ActiveMiB);
    }

    [Fact]
    public void Reconcile_DetectsAppliedRestart()
    {
        var pending = Firmware with { CurrentMiB = 81920 };   // requested 80 GB, restart pending
        Assert.True(pending.RestartPending);
        var afterReboot = AllocationStore.Reconcile(pending, Laptop with { CarveoutGB = 80 });
        Assert.Equal(81920, afterReboot.ActiveMiB);
        Assert.False(afterReboot.RestartPending);
    }

    [Fact]
    public void WhatIfRows_AreRoundValuesPlusLimitsAndActive()
    {
        var rows = UnifiedMemory.ProjectOptions(Laptop, Firmware).Select(r => (int)Math.Round(r.CarveoutGB * 1024)).ToList();
        Assert.Equal(4096, rows.First());
        Assert.Equal(98304, rows.Last());
        Assert.Contains(64000, rows);
        Assert.True(rows.Count <= 16);
        Assert.Equal(rows.OrderBy(x => x), rows);
    }
}
