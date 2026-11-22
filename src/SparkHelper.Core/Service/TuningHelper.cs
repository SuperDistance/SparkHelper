using System.Diagnostics;
using System.Security.Principal;
using SparkHelper.Core.Config;
using SparkHelper.Core.Tuning;

namespace SparkHelper.Core.Service;

/// <summary>
/// Applies admin-only tuning (the GPU clock cap) without a UAC prompt each time, G-Helper style:
/// a one-time elevated install copies the self-contained CLI to Program Files (admin-only, so the elevated
/// binary cannot be swapped by a normal process) and registers a scheduled task that runs it with highest
/// privileges at logon and on resume. Profile switches trigger the same task on demand. The task only reads
/// the current profile's GPU cap from the user's config and clamps it to the driver's range.
/// </summary>
public static class TuningHelper
{
    public const string TaskPath = @"\SparkHelper\";
    public const string TaskName = "ApplyTuning";
    public static string FullTaskName => TaskPath + TaskName;
    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SparkHelper");
    public static string HelperExe => Path.Combine(InstallDir, "spark.exe");

    public static bool IsInstalled => File.Exists(HelperExe) && Schtasks("/query", "/tn", FullTaskName).Code == 0;

    /// <summary>True when <paramref name="exe"/> is a self-contained single-file build (no loose dlls / no .NET install needed).</summary>
    public static bool IsSingleFile(string exe) => !File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "SparkHelper.Core.dll"));

    /// <summary>Must run elevated. Returns a human-readable result.</summary>
    public static string Install(string sourceExe)
    {
        if (!Elevation.IsElevated) return "install needs administrator rights";
        if (!IsSingleFile(sourceExe)) return "install from the published single-file spark.exe (dotnet publish), not a debug build";
        Directory.CreateDirectory(InstallDir);
        if (!string.Equals(Path.GetFullPath(sourceExe), Path.GetFullPath(HelperExe), StringComparison.OrdinalIgnoreCase))
            File.Copy(sourceExe, HelperExe, overwrite: true);

        string sid = WindowsIdentity.GetCurrent().User!.Value;
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>SparkHelper: apply the profile for the current power source and its GPU clock cap (logon, resume, AC/battery change, on demand).</Description></RegistrationInfo>
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{sid}</UserId><Delay>PT20S</Delay></LogonTrigger>
                <EventTrigger><Enabled>true</Enabled><Delay>PT10S</Delay>
                  <Subscription>&lt;QueryList&gt;&lt;Query Id="0" Path="System"&gt;&lt;Select Path="System"&gt;*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1]]&lt;/Select&gt;&lt;/Query&gt;&lt;/QueryList&gt;</Subscription>
                </EventTrigger>
                <EventTrigger><Enabled>true</Enabled><Delay>PT2S</Delay>
                  <Subscription>&lt;QueryList&gt;&lt;Query Id="0" Path="System"&gt;&lt;Select Path="System"&gt;*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=105]]&lt;/Select&gt;&lt;/Query&gt;&lt;/QueryList&gt;</Subscription>
                </EventTrigger>
              </Triggers>
              <Principals><Principal id="Author"><UserId>{sid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT1M</ExecutionTimeLimit><Hidden>true</Hidden><StartWhenAvailable>true</StartWhenAvailable>
              </Settings>
              <Actions Context="Author"><Exec><Command>"{HelperExe}"</Command><Arguments>apply-tuning</Arguments></Exec></Actions>
            </Task>
            """;
        string tmp = Path.Combine(Path.GetTempPath(), $"sparkhelper-task-{Guid.NewGuid():N}.xml");
        File.WriteAllText(tmp, xml, System.Text.Encoding.Unicode);
        try
        {
            var r = Schtasks("/create", "/tn", FullTaskName, "/xml", tmp, "/f");
            return r.Code == 0 ? $"Installed {HelperExe} and task {FullTaskName} (logon, resume, AC/battery change)." : $"task creation failed: {r.Output}";
        }
        finally { File.Delete(tmp); }
    }

    public static string Uninstall()
    {
        if (!Elevation.IsElevated) return "uninstall needs administrator rights";
        var r = Schtasks("/delete", "/tn", FullTaskName, "/f");
        try { if (Directory.Exists(InstallDir)) Directory.Delete(InstallDir, true); } catch (Exception e) { return $"task removed ({r.Code}); folder: {e.Message}"; }
        return "Uninstalled helper and task.";
    }

    /// <summary>Asks the installed task to apply the current profile now (no UAC). Returns false if not installed.</summary>
    public static bool TriggerApply() => IsInstalled && Schtasks("/run", "/tn", FullTaskName).Code == 0;

    /// <summary>
    /// Executed by the task (elevated) at logon, resume, power-source change and on demand.
    /// With auto-switch on and the current profile not matching the power source, the whole profile for that source
    /// is applied (including the GPU cap); otherwise only the current profile's GPU cap is re-applied.
    /// </summary>
    public static string ApplyFromConfig()
    {
        var cfg = AppConfig.Load();
        if (cfg.AutoSwitch)
        {
            bool ac = Power.ModeManager.OnAc();
            string want = cfg.ProfileFor(ac);
            if (!want.Equals(cfg.CurrentMode, StringComparison.OrdinalIgnoreCase) && cfg.Find(want) is { } target)
            {
                var steps = Power.ModeManager.ApplyAsync(cfg, target, remember: false).GetAwaiter().GetResult();
                var problems = steps.Where(s => !s.EndsWith("OK") && !s.Contains("OK (")).ToList();
                return Log($"auto-switch ({(ac ? "AC" : "battery")}) -> '{target.Name}'{(problems.Count == 0 ? ": OK" : ": " + string.Join(" | ", problems))}");
            }
        }
        return Log(ApplyGpuCap(cfg));
    }

    static string Log(string result)
    {
        try
        {
            Directory.CreateDirectory(AppConfig.LogFolder);
            File.AppendAllText(Path.Combine(AppConfig.LogFolder, "tuning-helper.log"), $"{DateTime.Now:o} {result}{Environment.NewLine}");
        }
        catch { }
        return result;
    }

    static string ApplyGpuCap(AppConfig cfg)
    {
        var mode = cfg.Find(cfg.CurrentMode);
        // No matching profile (e.g. "Windows" after Restore) means: driver defaults, i.e. uncapped.
        uint? cap = mode is null ? 0 : mode.GpuMaxClockMHz;
        string result = cap switch
        {
            null => $"profile '{cfg.CurrentMode}': no GPU cap setting, left unchanged",
            0 => $"profile '{cfg.CurrentMode}': GPU uncapped -> {GpuTuning.Describe(GpuTuning.ResetClocks())}",
            _ => $"profile '{cfg.CurrentMode}': GPU cap {cap} MHz -> {GpuTuning.Describe(GpuTuning.LockClocks(GpuTuning.Capabilities().MinMHz, cap.Value))}",
        };
        return result;
    }

    static (int Code, string Output) Schtasks(params string[] args)
    {
        var psi = new ProcessStartInfo("schtasks.exe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, o.Trim());
    }
}
