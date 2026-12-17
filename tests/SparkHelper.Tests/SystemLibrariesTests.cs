using System.Runtime.InteropServices;
using SparkHelper.Core.Native;
using Xunit;

namespace SparkHelper.Tests;

/// <summary>Native libraries named by SparkHelper's P/Invokes are loaded from System32 by full path only.</summary>
public class SystemLibrariesTests
{
    [Theory]
    [InlineData("nvml.dll", "nvml.dll")]
    [InlineData("nvapia64.dll", "nvapia64.dll")]
    [InlineData("kernel32", "kernel32.dll")]   // no extension: ".dll", as LoadLibrary does
    [InlineData("powrprof.dll", "powrprof.dll")]
    public void PlainNames_MapToSystem32(string name, string file) =>
        Assert.Equal(Path.Combine(Environment.SystemDirectory, file), SystemLibraries.SystemPath(name));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(@"..\nvml.dll")]
    [InlineData(@"sub\nvml.dll")]
    [InlineData("sub/nvml.dll")]
    [InlineData(@"C:\Temp\nvml.dll")]
    public void NamesWithFolders_AreNotMapped(string name) => Assert.Null(SystemLibraries.SystemPath(name));

    [Fact]
    public void Resolve_LoadsFromSystem32()
    {
        IntPtr handle = SystemLibraries.Resolve("kernel32", typeof(SystemLibrariesTests).Assembly, null);
        Assert.NotEqual(IntPtr.Zero, handle);
        Assert.True(NativeLibrary.TryGetExport(handle, "GetCurrentProcessId", out _));
    }

    [Fact]
    public void Resolve_MissingFromSystem32_FailsInsteadOfSearchingElsewhere()
    {
        // A library copied next to the test assembly must not be picked up: only System32 counts.
        string name = $"sparkhelper-planted-{Guid.NewGuid():N}.dll";
        string planted = Path.Combine(AppContext.BaseDirectory, name);
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), planted);
        try
        {
            Assert.Throws<DllNotFoundException>(() => SystemLibraries.Resolve(name, typeof(SystemLibrariesTests).Assembly, null));
        }
        finally { try { File.Delete(planted); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
