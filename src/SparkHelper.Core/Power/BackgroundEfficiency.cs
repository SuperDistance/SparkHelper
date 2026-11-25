using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SparkHelper.Core.Power;

/// <summary>
/// Keeps chosen background apps in Windows "Efficiency mode" (EcoQoS: ProcessPowerThrottling / EXECUTION_SPEED), the
/// same switch Task Manager offers. The scheduler then prefers the efficiency cores and lower clocks for them; on the
/// N1X a 4-thread load moved from 3.0 P-core / 0.2 E-core busy cores to 1.25 / 3.35. Windows forgets the setting when
/// the app restarts, so the tray app re-applies it periodically. No admin rights for the user's own processes; it never
/// touches system or elevated processes it cannot open.
/// </summary>
public static class BackgroundEfficiency
{
    [StructLayout(LayoutKind.Sequential)] struct PowerThrottlingState { public uint Version, ControlMask, StateMask; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessInformation(IntPtr h, int cls, ref PowerThrottlingState info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    const int ProcessPowerThrottling = 4;
    const uint ExecutionSpeed = 1, ProcessSetInformation = 0x0200;

    /// <summary>Apps that are safe to throttle by default suggestions (sync / tracking agents).</summary>
    public static readonly string[] Suggested = { "OneDrive", "OneDrive.Sync.Service", "ManicTime", "ManicTimeClient", "ManicTimeProcessMonitor" };

    /// <summary>Case-insensitive name match without ".exe"; a trailing '*' matches a prefix.</summary>
    public static bool Matches(string processName, IEnumerable<string> rules) => rules.Any(r =>
    {
        string rule = r.Trim();
        if (rule.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) rule = rule[..^4];
        return rule.EndsWith('*')
            ? processName.StartsWith(rule[..^1], StringComparison.OrdinalIgnoreCase)
            : processName.Equals(rule, StringComparison.OrdinalIgnoreCase);
    });

    /// <summary>Sets (or clears) Efficiency mode on one process. False when it cannot be opened (system / elevated / exited).</summary>
    public static bool Set(int pid, bool efficient)
    {
        IntPtr h = OpenProcess(ProcessSetInformation, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            var s = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed, StateMask = efficient ? ExecutionSpeed : 0 };
            return SetProcessInformation(h, ProcessPowerThrottling, ref s, Marshal.SizeOf<PowerThrottlingState>());
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Applies Efficiency mode to every running process matching <paramref name="rules"/>. Returns (applied, failed) names.</summary>
    public static (List<string> Applied, List<string> Failed) Apply(IReadOnlyCollection<string> rules)
    {
        var ok = new List<string>(); var failed = new List<string>();
        if (rules.Count == 0) return (ok, failed);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (!Matches(p.ProcessName, rules)) continue;
                (Set(p.Id, true) ? ok : failed).Add($"{p.ProcessName} ({p.Id})");
            }
        }
        return (ok, failed);
    }

    /// <summary>Clears Efficiency mode on the matching processes (used when an app is removed from the list).</summary>
    public static int Clear(IReadOnlyCollection<string> rules)
    {
        int n = 0;
        foreach (var p in Process.GetProcesses())
            using (p) if (Matches(p.ProcessName, rules) && Set(p.Id, false)) n++;
        return n;
    }
}
