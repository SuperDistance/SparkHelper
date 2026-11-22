namespace SparkHelper.App;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Elevated helper mode: "SparkHelper.exe --bios-fan on|off --result <file>" (launched via UAC by the UI).
        int bf = Array.IndexOf(args, "--bios-fan");
        if (bf >= 0)
        {
            string value = bf + 1 < args.Length && args[bf + 1] == "on" ? "Enable" : "Disable";
            int ri = Array.IndexOf(args, "--result");
            string output;
            try { output = $"Fan Always On -> {value}: {Core.Firmware.HpBios.Describe(Core.Firmware.HpBios.Set(Core.Firmware.HpBios.FanAlwaysOn, value))}"; }
            catch (Exception e) { output = $"error: {e.Message}"; }
            if (ri >= 0 && ri + 1 < args.Length) File.WriteAllText(args[ri + 1], output);
            return;
        }

        using var mutex = new Mutex(true, @"Local\SparkHelper.SingleInstance", out bool first);
        if (!first) return;   // already running in the tray
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(startHidden: args.Contains("--tray")));
    }
}
