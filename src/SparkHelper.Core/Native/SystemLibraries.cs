using System.Reflection;
using System.Runtime.InteropServices;

namespace SparkHelper.Core.Native;

/// <summary>
/// Loads every library that SparkHelper's own P/Invokes name from System32 by full path, and from nowhere else.
///
/// All of them live there: the Windows DLLs, and the NVIDIA driver's nvml.dll, nvapia64.dll and FvSDK_arm64.dll.
/// <see cref="DefaultDllImportSearchPathsAttribute"/> alone is not enough: .NET first probes the folders the host
/// lists for native libraries, and for a self-contained app that includes the application folder, whatever the
/// attribute says. The tuning helper and the GPU clock cap run elevated, possibly from a portable, user-writable
/// folder, where a planted nvml.dll would otherwise load into an administrator process.
///
/// The resolver only covers the assemblies registered here; the .NET runtime, WinForms and WPF load their own native
/// parts as before.
/// </summary>
public static class SystemLibraries
{
    static readonly HashSet<Assembly> Registered = [];

    /// <summary>
    /// Registers the resolver for SparkHelper.Core and <paramref name="entry"/>. Call it first thing in Main, before any
    /// P/Invoke runs: a library already loaded by name stays loaded.
    /// </summary>
    public static void Protect(Assembly entry)
    {
        lock (Registered)
        {
            foreach (var assembly in new[] { typeof(SystemLibraries).Assembly, entry })
                if (Registered.Add(assembly)) NativeLibrary.SetDllImportResolver(assembly, Resolve);
        }
    }

    /// <summary>
    /// The System32 path for a library named in a DllImport, or null for a name that is not a plain file name
    /// (a full path or one with folders in it is left to the default rules; SparkHelper has none).
    /// Like LoadLibrary, a name without an extension gets ".dll".
    /// </summary>
    internal static string? SystemPath(string libraryName)
    {
        if (string.IsNullOrWhiteSpace(libraryName) || Path.GetFileName(libraryName) != libraryName || libraryName is "." or "..") return null;
        string file = Path.HasExtension(libraryName) ? libraryName : libraryName + ".dll";
        return Path.Combine(Environment.SystemDirectory, file);
    }

    internal static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (SystemPath(libraryName) is not string path) return IntPtr.Zero;
        // Not found or not loadable in System32: fail the way a missing library always has (DllNotFoundException,
        // which the callers handle) instead of falling back to a search that includes the application folder.
        return NativeLibrary.TryLoad(path, out IntPtr handle) ? handle
            : throw new DllNotFoundException($"{libraryName} was not found in {Environment.SystemDirectory}.");
    }
}
