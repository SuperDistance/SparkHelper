using SparkHelper.Core.Config;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Diagnostics;

public sealed record DrainResult(string Profile, int Samples, double AvgW, double MedianW, double EstHours);

/// <summary>
/// Idle battery drain per profile, measured by the fuel gauge only (no NVML / GPU queries during sampling, so the
/// measurement itself does not wake the GPU). Leave the laptop idle with the screen on while it runs.
/// </summary>
public static class DrainTest
{
    public static async Task<List<DrainResult>> RunAsync(AppConfig cfg, IEnumerable<string> profiles, int seconds,
        Action<string>? progress = null, CancellationToken ct = default)
    {
        if (SensorHub.ReadBattery() is not { Discharging: true })
            throw new InvalidOperationException("Unplug the charger first (the fuel gauge only reports system draw while discharging).");
        var results = new List<DrainResult>();
        try
        {
            foreach (var name in profiles)
            {
                var mode = cfg.Find(name) ?? throw new ArgumentException($"No profile '{name}'.");
                await ModeManager.ApplyAsync(cfg, mode, remember: false);
                progress?.Invoke($"{mode.Name}: settling 45 s, then sampling {seconds} s (keep the laptop idle)");
                await Task.Delay(TimeSpan.FromSeconds(45), ct);
                var w = new List<double>();
                var end = DateTime.UtcNow.AddSeconds(seconds);
                while (DateTime.UtcNow < end)
                {
                    var b = SensorHub.ReadBattery();
                    if (b is null || !b.Discharging) throw new InvalidOperationException("Charger reconnected — test aborted (check for a flapping USB-C connection).");
                    if (b.SystemDrawW is double d && d > 0) w.Add(d);
                    await Task.Delay(2000, ct);
                }
                w.Sort();
                double avg = w.Count == 0 ? 0 : w.Average(), med = w.Count == 0 ? 0 : w[w.Count / 2];
                double remainingWh = SensorHub.ReadBattery()?.RemainingWh ?? 0;
                results.Add(new DrainResult(mode.Name, w.Count, avg, med, med > 0 ? remainingWh / med : 0));
            }
        }
        finally
        {
            // Back to whatever auto-switch wants for the current power source.
            if (cfg.Find(cfg.ProfileFor(ModeManager.OnAc())) is { } back) await ModeManager.ApplyAsync(cfg, back, remember: false);
        }
        return results;
    }
}
