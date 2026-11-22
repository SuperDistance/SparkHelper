namespace SparkHelper.App;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        int eb = Array.IndexOf(args, "--export-brand");
        if (eb >= 0) { Branding.ExportAll(eb + 1 < args.Length ? args[eb + 1] : "brand"); return; }

        // Elevated helper mode (launched through UAC by the UI):
        //   SparkHelper.exe --gpu-lock <min> <max> --result <file>   |   SparkHelper.exe --gpu-reset --result <file>
        int gl = Array.IndexOf(args, "--gpu-lock"), gr = Array.IndexOf(args, "--gpu-reset");
        if (gl >= 0 || gr >= 0)
        {
            int ri = Array.IndexOf(args, "--result");
            string output;
            try
            {
                output = gr >= 0
                    ? $"GPU clocks reset: {Core.Tuning.GpuTuning.Describe(Core.Tuning.GpuTuning.ResetClocks())}"
                    : $"GPU clock cap {args[gl + 1]}-{args[gl + 2]} MHz: {Core.Tuning.GpuTuning.Describe(Core.Tuning.GpuTuning.LockClocks(uint.Parse(args[gl + 1]), uint.Parse(args[gl + 2])))} (until reboot)";
            }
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
