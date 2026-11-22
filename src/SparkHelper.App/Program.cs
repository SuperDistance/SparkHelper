namespace SparkHelper.App;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\SparkHelper.SingleInstance", out bool first);
        if (!first) return;   // already running in the tray
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(startHidden: args.Contains("--tray")));
    }
}
