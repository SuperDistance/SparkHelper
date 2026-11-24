using System.Diagnostics;
using System.Security.Principal;

namespace SparkHelper.Core;

/// <summary>Runs a SparkHelper executable elevated for a single admin-only action (UAC prompt).</summary>
public static class Elevation
{
    public static bool IsElevated => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>
    /// Re-launches <paramref name="exe"/> elevated with <paramref name="args"/> plus "--result &lt;file&gt;",
    /// waits, and returns what the elevated instance wrote to that file.
    /// </summary>
    public static string RunElevated(string exe, IEnumerable<string> args)
    {
        string result = Path.Combine(Path.GetTempPath(), $"sparkhelper-{Guid.NewGuid():N}.txt");
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.SystemDirectory,
        };
        foreach (string arg in args) psi.ArgumentList.Add(arg);
        psi.ArgumentList.Add("--result");
        psi.ArgumentList.Add(result);
        try
        {
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            return File.Exists(result) ? File.ReadAllText(result).Trim() : $"elevated run exited with code {p.ExitCode}";
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { return "cancelled at the UAC prompt"; }
        finally { try { File.Delete(result); } catch { } }
    }
}
