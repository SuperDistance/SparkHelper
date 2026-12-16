using SparkHelper.Core.Config;
using SparkHelper.Core.Power;

namespace SparkHelper.Cli;

/// <summary>`spark efficiency …`: keep background apps in Windows Efficiency mode (EcoQoS, efficiency cores).</summary>
internal static class EfficiencyCommand
{
    public const string Help = """
      spark efficiency [list]              background apps kept in Efficiency mode (efficiency cores, lower clocks)
      spark efficiency add NAME... | remove NAME... | suggest | apply | clear
    """;

    public static int Run(string[] args)
    {
        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        var names = args.Skip(1).Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        switch (sub)
        {
            case "list":
                var cfg = AppConfig.Load();
                Console.WriteLine(cfg.EfficiencyApps.Count == 0 ? "No apps (off). Try: spark efficiency suggest" : "Efficiency mode: " + string.Join(", ", cfg.EfficiencyApps));
                Console.WriteLine("The tray app re-applies it every 30 s. Running matches: " +
                    string.Join(", ", System.Diagnostics.Process.GetProcesses().Where(p => BackgroundEfficiency.Matches(p.ProcessName, cfg.EfficiencyApps)).Select(p => $"{p.ProcessName} ({p.Id})").DefaultIfEmpty("none")));
                return 0;
            case "add" or "suggest":
                if (sub == "suggest") names = BackgroundEfficiency.Suggested.ToList();
                if (names.Count == 0) { Console.WriteLine(Help); return 2; }
                var c1 = AppConfig.Update(c => { foreach (var n in names) if (!c.EfficiencyApps.Contains(n, StringComparer.OrdinalIgnoreCase)) c.EfficiencyApps.Add(n); });
                Report(BackgroundEfficiency.Apply(c1.EfficiencyApps));
                return 0;
            case "remove":
                AppConfig.Update(c => c.EfficiencyApps.RemoveAll(e => names.Contains(e, StringComparer.OrdinalIgnoreCase)));
                Console.WriteLine($"Removed; Efficiency mode cleared on {BackgroundEfficiency.Clear(names)} process(es).");
                return 0;
            case "apply": Report(BackgroundEfficiency.Apply(AppConfig.Load().EfficiencyApps)); return 0;
            case "clear":
                var all = AppConfig.Load().EfficiencyApps.ToList();
                AppConfig.Update(c => c.EfficiencyApps.Clear());
                Console.WriteLine($"List cleared; Efficiency mode removed from {BackgroundEfficiency.Clear(all)} process(es).");
                return 0;
            default: Console.WriteLine(Help); return 2;
        }
    }

    static void Report((List<string> Applied, List<string> Failed) r)
    {
        Console.WriteLine("Efficiency mode on: " + (r.Applied.Count == 0 ? "no running match" : string.Join(", ", r.Applied)));
        if (r.Failed.Count > 0) Console.WriteLine("Could not open (system/elevated): " + string.Join(", ", r.Failed));
    }
}
