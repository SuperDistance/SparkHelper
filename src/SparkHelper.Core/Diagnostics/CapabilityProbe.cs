using System.Management;
using SparkHelper.Core.Memory;
using SparkHelper.Core.Native;
using SparkHelper.Core.NvApp;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Diagnostics;

public enum ProbeStatus { Ok, Limited, Missing, NeedsAdmin }

public sealed record ProbeResult(string Area, string Item, ProbeStatus Status, string Detail);

/// <summary>
/// Reports which hardware interfaces this machine actually exposes. G-Helper's equivalent is its
/// model detection; here we probe instead of keeping a model list, because RTX Spark OEMs differ.
/// </summary>
public static class CapabilityProbe
{
    public static async Task<List<ProbeResult>> RunAsync()
    {
        var r = new List<ProbeResult>();

        // --- CPU
        var cpus = CpuTopology.Cpus;
        r.Add(new("CPU", "Topology", cpus.Count > 0 ? ProbeStatus.Ok : ProbeStatus.Missing,
            $"{cpus.Count} logical CPUs, {CpuTopology.PerformanceCores.Count()} P / {CpuTopology.EfficiencyCores.Count()} E" +
            $" (P mask 0x{CpuTopology.Mask(CpuTopology.PerformanceCores):X}, E mask 0x{CpuTopology.Mask(CpuTopology.EfficiencyCores):X})"));

        // --- GPU / NVML
        if (!Nvml.Available) r.Add(new("GPU", "NVML", ProbeStatus.Missing, Nvml.Error ?? "unavailable"));
        else
        {
            r.Add(new("GPU", "NVML", ProbeStatus.Ok, $"driver {Nvml.DriverVersion()}"));
            foreach (var g in Nvml.Read())
                r.Add(new("GPU", g.Name, ProbeStatus.Ok, $"power {g.PowerW:0.00} W, temp {g.TempC} C, clock {g.ClockMHz} MHz, pstate P{g.PState}, reasons {g.ReasonsText}"));
            if (Nvml.GpuHandle() is IntPtr h)
            {
                int pl = NvmlApi.nvmlDeviceGetPowerManagementLimit(h, out uint plmw);
                r.Add(new("GPU", "Power limit (TGP)", pl == 0 ? ProbeStatus.Ok : ProbeStatus.Missing,
                    pl == 0 ? $"{plmw / 1000.0:0.#} W" : $"not exposed (NVML {pl}) - SoC power is firmware-managed"));
                int fan = NvmlApi.nvmlDeviceGetFanSpeed(h, out uint pct);
                r.Add(new("Fan", "NVML fan speed", fan == 0 ? ProbeStatus.Ok : ProbeStatus.Missing, fan == 0 ? $"{pct}%" : $"not exposed (NVML {fan})"));
            }
        }

        // --- Battery / platform power
        var bat = SensorHub.ReadBattery();
        r.Add(new("Power", "Battery fuel gauge", bat is null ? ProbeStatus.Missing : ProbeStatus.Ok,
            bat is null ? "no battery" : $"{bat.Percent:0}% {(bat.AcOnline ? "AC" : "battery")}, rate {bat.RateW:+0.0;-0.0} W (system draw is exact only on battery)"));
        using (var q = new PdhQuery())
        using (var hub = new SensorHub())
        {
            bool ok = q.Add(@"\Power Meter(_Total)\Power");
            q.Add(CpuPowerMeter.Counter);
            q.Collect(); Thread.Sleep(1100); q.Collect();
            var rails = q.GetInstances(CpuPowerMeter.Counter);
            var cpuPower = CpuPowerMeter.Read(rails);
            if (cpuPower is null)
            {
                await hub.WaitForCpuPowerAsync(TimeSpan.FromSeconds(6));
                cpuPower = hub.Sample().Cpu.Power;
            }
            r.Add(new("CPU", "Energy Meter (EMI) rails", rails.Count > 0 ? ProbeStatus.Ok : ProbeStatus.Missing,
                rails.Count > 0 ? string.Join(", ", rails.Select(rail => rail.Name)) : "no instances"));
            r.Add(new("CPU", "Measured power", cpuPower is null ? ProbeStatus.Missing : ProbeStatus.Ok,
                cpuPower is null ? $"no readable Windows CPU rail; {hub.CpuPowerStatus}" : $"{cpuPower.Watts:0.###} W ({cpuPower.Scope}, {cpuPower.Source})"));
            r.Add(new("Power", "ACPI Power Meter", ok ? ProbeStatus.Limited : ProbeStatus.Missing,
                ok ? $"{q.Get(@"\Power Meter(_Total)\Power") / 1000.0:0.0} W (noisy; not correlated with load in testing)" : "absent"));
        }
        r.Add(new("Power", "Windows power mode", ProbeStatus.Ok, PowerControl.GetOverlay().ToString()));
        r.Add(new("Power", "CPU max state / boost", PowerControl.GetCpuMax(true) is null ? ProbeStatus.Missing : ProbeStatus.Ok,
            $"AC {PowerControl.GetCpuMax(true)}% / DC {PowerControl.GetCpuMax(false)}%, boost {PowerControl.GetBoost(true)}/{PowerControl.GetBoost(false)}"));

        // --- Memory
        var m = UnifiedMemory.Read();
        r.Add(m.Unified
            ? new("Memory", "Unified memory split", ProbeStatus.Ok,
                $"installed {m.InstalledGB:0} GB, GPU carve-out {m.CarveoutGB:0.0} GB, OS RAM {m.OsVisibleGB:0.0} GB, shared-to-GPU {m.SharedGpuGB:0.0} GB")
            : new("Memory", "Unified memory split", ProbeStatus.Missing, m.CarveoutGB is double vram
                ? $"not a unified-memory GPU: {vram:0.0} GB of separate video memory, Windows sees {m.OsVisibleGB:0.0} of {m.InstalledGB:0} GB"
                : "no NVIDIA GPU memory reported"));

        var thermal = ThermalPresetRegistry.BuiltIn.Resolve(null);
        r.Add(thermal.Selection is not null && thermal.Provider is { } provider
            ? new("Firmware", "Thermal presets", ProbeStatus.Ok,
                $"{provider.Label} [{provider.Id}] · {string.Join(", ", provider.Presets.Select(p => p.Id))} · default {provider.DefaultPresetId}. Changes require the tuning helper or elevation.")
            : new("Firmware", "Thermal presets", thermal.Status == ThermalPresetResolutionStatus.Unavailable ? ProbeStatus.Missing : ProbeStatus.Limited, thermal.Message));

        // --- Additional firmware diagnostics, only for the vendor whose interface is present
        // and never before the opt-in on a model that interface was not validated on.
        if (Sustained.PlatformIdentity.Current.Has(HpThermalProfile.InterfaceId)
            && thermal.Status != ThermalPresetResolutionStatus.ExperimentalNotEnabled)
        {
            r.Add(ProbeWmi("Firmware", "HP BIOS settings (root\\HP\\InstrumentedBIOS)", @"root\HP\InstrumentedBIOS", "SELECT Name FROM HPBIOS_BIOSEnumeration"));
            r.Add(ProbeWmi("Firmware", "HP CPS command interface (root\\wmi)", @"root\wmi", "SELECT InstanceName FROM hpCpsPubGetSetCommand"));
        }
        r.Add(ProbeWmi("Fan", "ACPI fan (Win32_Fan)", @"root\cimv2", "SELECT Name, DesiredSpeed FROM Win32_Fan", limitedNote: "present, no speed or curve control"));

        // --- NVIDIA app
        var url = NvAppClient.DiscoverUrl();
        if (url is null) r.Add(new("NVIDIA app", "MCP server", ProbeStatus.Missing, "server.json not found (is the NVIDIA app running?)"));
        else
        {
            try
            {
                using var nv = new NvAppClient();
                await nv.ConnectAsync();
                var tools = await nv.ListToolsAsync();
                r.Add(new("NVIDIA app", "MCP server", ProbeStatus.Ok, $"connected, {tools.Count} tools"));
                var bb = await nv.GetBatteryBoostAsync();
                r.Add(new("NVIDIA app", "Battery Boost", bb is null ? ProbeStatus.Missing : ProbeStatus.Ok, bb is null ? "unavailable" : $"supported={bb.Value.Supported}, enabled={bb.Value.Enabled}"));
                r.Add(new("NVIDIA app", "GPU memory allocation via MCP", ProbeStatus.Missing,
                    "not exposed by MCP; lives in CEF plugin NvCplDisplayPlugin (Get/Set/RestoreGpuMemoryAllocation)"));
            }
            catch (Exception e) { r.Add(new("NVIDIA app", "MCP server", ProbeStatus.Missing, e.Message)); }
        }
        return r;
    }

    static ProbeResult ProbeWmi(string area, string item, string ns, string query, string? limitedNote = null)
    {
        try
        {
            using var s = new ManagementObjectSearcher(new ManagementScope(ns), new ObjectQuery(query));
            int n = s.Get().Count;
            if (n == 0) return new(area, item, ProbeStatus.Missing, "no instances");
            return new(area, item, limitedNote is null ? ProbeStatus.Ok : ProbeStatus.Limited, limitedNote ?? $"{n} instances");
        }
        catch (ManagementException e) when (e.ErrorCode == ManagementStatus.AccessDenied)
        { return new(area, item, ProbeStatus.NeedsAdmin, "access denied - run elevated to inspect"); }
        catch (UnauthorizedAccessException) { return new(area, item, ProbeStatus.NeedsAdmin, "access denied - run elevated to inspect"); }
        catch (Exception e) { return new(area, item, ProbeStatus.Missing, e.Message); }
    }
}
