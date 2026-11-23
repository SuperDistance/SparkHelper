using System.Text.Json;
using System.Text.Json.Serialization;
using SparkHelper.Core.Tuning;

namespace SparkHelper.Cli;

/// <summary>`spark undervolt …`: read-only GPU voltage / V-F curve capability report.</summary>
internal static class UndervoltCommand
{
    public const string Help = """
      spark undervolt probe [--json]       read-only: GPU core voltage, V/F curve and offset capabilities (no writes)
      spark undervolt watch [--seconds N]  read-only: core voltage vs clock/power under load, mapped onto the V/F curve
      spark undervolt status | plan | reset   settings, the step plan (0 to −50 mV) and what each step needs; reset to stock
    """;

    public static int Run(string[] args)
    {
        var a = args.Select(x => x.Trim().ToLowerInvariant()).ToList();
        if (a.Count > 0 && a[0] == "watch") return Watch(int.TryParse(a.SkipWhile(x => x != "--seconds").Skip(1).FirstOrDefault(), out int sec) ? sec : 30);
        if (a.Count > 0 && a[0] is "status" or "plan" or "reset") return StatusPlanReset(a[0]);
        if (a.Count == 0 || a[0] != "probe") { Console.WriteLine(Help); return 2; }
        var r = UndervoltProbe.Run();
        if (a.Contains("--json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(r, new JsonSerializerOptions
            { WriteIndented = true, Converters = { new JsonStringEnumConverter() }, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            return 0;
        }
        Console.WriteLine($"Driver {r.Driver ?? "–"} | architecture {(r.Architecture is int arch ? $"0x{arch:X}" : "–")} | core voltage {(r.CoreVoltageMv is double mv ? $"{mv:0.0} mV" : "not readable")}");
        foreach (var p in r.Probes)
            Console.WriteLine($"  {p.Interface,-5} {p.Call,-52} {p.StatusText,-28} {p.Finding}");
        if (r.Curve.Count > 0)
            Console.WriteLine("  V/F curve: " + string.Join(" ", r.Curve.Where((_, i) => i % Math.Max(1, r.Curve.Count / 12) == 0).Select(v => $"{v.VoltageMv}mV@{v.FreqMHz}")));
        Console.WriteLine($"\n{r.Support}: {r.Verdict}\n{r.Alternative}");
        return 0;
    }

    static int StatusPlanReset(string what)
    {
        var report = UndervoltProbe.Run();
        var backend = new NvidiaUndervoltBackend(report);
        var cfg = SparkHelper.Core.Config.AppConfig.Load();
        if (what == "reset") { Console.WriteLine(backend.Reset().Message); return 0; }
        Console.WriteLine($"Support: {backend.Support}. {backend.Explanation}");
        Console.WriteLine($"Writes approved: {cfg.Undervolt.WritesApproved} · auto-apply at startup: never");
        if (what == "plan")
        {
            Console.WriteLine("Plan (each step only if the previous passed; stock is restored after the run or on any failure):");
            foreach (var mv in UndervoltSettings.Steps)
                Console.WriteLine($"  {mv,6} mV  readback within ±{UndervoltExperiment.ReadbackToleranceMv} mV, CUDA results correct, no driver reset, SoC/GPU < {UndervoltExperiment.ThermalAnomalyC} °C, throughput ≥ baseline −{UndervoltExperiment.ThroughputTolerance:P0}");
            Console.WriteLine(backend.Support == UndervoltSupport.Possible ? "Ready for approval." : "Not runnable on this driver: " + backend.Explanation);
        }
        return 0;
    }

    static int Watch(int seconds)
    {
        var curve = UndervoltProbe.Run().Curve;
        Console.WriteLine("time      core mV  curve mV@clk   GPU MHz   GPU W  util  reasons");
        var stats = new List<(double Mv, double Mhz, double W)>();
        for (int i = 0; i < seconds; i++)
        {
            var g = SparkHelper.Core.Sensors.Nvml.Read().FirstOrDefault(x => !x.IsNpu);
            double? mv = UndervoltProbe.ReadCoreMv();
            int? cv = g?.ClockMHz is uint c ? UndervoltProbe.CurveVoltageFor(curve, c) : null;
            Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {mv,7:0.0}  {cv,8}       {g?.ClockMHz,7}  {g?.PowerW,6:0.0}  {g?.UtilPct,4}  {g?.ReasonsText}");
            if (mv is double m && g is { ClockMHz: uint mhz, PowerW: double w, UtilPct: >= 70 }) stats.Add((m, mhz, w));
            Thread.Sleep(1000);
        }
        if (stats.Count > 0)
            Console.WriteLine($"busy samples {stats.Count}: core {stats.Min(x => x.Mv):0}–{stats.Max(x => x.Mv):0} mV (avg {stats.Average(x => x.Mv):0}), " +
                              $"{stats.Average(x => x.Mhz):0} MHz, {stats.Average(x => x.W):0.0} W; curve minimum {curve.FirstOrDefault()?.VoltageMv} mV");
        return 0;
    }
}
