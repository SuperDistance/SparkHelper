using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Diagnostics;

public sealed record PhaseResult(string Phase, int Samples, double SystemW, double SystemMedianW, double? GpuW, double? CpuUtil, double? FreqMHz, double? MaxTempC);

/// <summary>
/// Measures CPU power by difference: on battery the fuel gauge reports whole-system draw,
/// so (load phase - idle phase) is the power attributable to that load.
/// Runs idle, E-cores, P-cores, all cores, idle.
/// </summary>
public static class PowerTest
{
    public static async Task<List<PhaseResult>> RunAsync(int seconds, Action<string>? progress = null, CancellationToken ct = default)
    {
        var bat = SensorHub.ReadBattery();
        if (bat is null) throw new InvalidOperationException("No battery: system draw cannot be measured.");
        if (!bat.Discharging) throw new InvalidOperationException("Unplug the charger first - the fuel gauge only measures system draw while discharging.");

        using var hub = new SensorHub();
        using var stress = new CpuStress();
        var phases = new (string Name, StressTarget? Target)[]
        {
            ("idle", null), ("e-cores", StressTarget.ECores), ("p-cores", StressTarget.PCores), ("all-cores", StressTarget.All), ("idle-after", null),
        };
        var results = new List<PhaseResult>();
        foreach (var (name, target) in phases)
        {
            progress?.Invoke($"{name}: {seconds}s");
            if (target is StressTarget t) stress.Start(t); else stress.Stop();
            await Task.Delay(TimeSpan.FromSeconds(6), ct);   // settle: fuel gauge lags a few seconds
            var samples = new List<SensorSnapshot>();
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end)
            {
                ct.ThrowIfCancellationRequested();
                samples.Add(hub.Sample());
                await Task.Delay(1000, ct);
            }
            stress.Stop();
            var sys = samples.Select(s => s.Battery?.SystemDrawW).Where(v => v.HasValue).Select(v => v!.Value).OrderBy(v => v).ToList();
            if (sys.Count == 0) throw new InvalidOperationException("Battery stopped discharging during the test (charger plugged in?).");
            results.Add(new PhaseResult(name, samples.Count, sys.Average(), sys[sys.Count / 2],
                Avg(samples.Select(s => s.Gpu?.PowerW)), Avg(samples.Select(s => s.Cpu.UtilPct)),
                Avg(samples.Select(s => s.Cpu.FreqMHz)), samples.Select(s => s.MaxThermalC ?? s.Gpu?.TempC).Max()));
            await Task.Delay(4000, ct);
        }
        return results;
    }

    static double? Avg(IEnumerable<double?> v) { var l = v.Where(x => x.HasValue).Select(x => x!.Value).ToList(); return l.Count == 0 ? null : l.Average(); }
    static double? Avg(IEnumerable<uint?> v) => Avg(v.Select(x => (double?)x));
}
