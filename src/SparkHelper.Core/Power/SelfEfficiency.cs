using System.Runtime;
using System.Runtime.InteropServices;

namespace SparkHelper.Core.Power;

/// <summary>
/// Puts this process itself into Windows Efficiency mode (EcoQoS) while it only sits in the tray: the scheduler then
/// prefers the efficiency cores and low clocks for it, and its memory pages are the first to be trimmed. The priority
/// class is left alone on purpose: the sustained controller has to get its turn next to an all-core load.
/// </summary>
public static class SelfEfficiency
{
    [StructLayout(LayoutKind.Sequential)] struct PowerThrottlingState { public uint Version, ControlMask, StateMask; }
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessInformation(IntPtr h, int cls, ref PowerThrottlingState info, int size);
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetProcessInformation")] static extern bool SetMemoryPriority(IntPtr h, int cls, ref uint priority, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessWorkingSetSizeEx(IntPtr h, nint min, nint max, uint flags);
    const int ProcessMemoryPriority = 0, ProcessPowerThrottling = 4;
    const uint ExecutionSpeed = 1, MemoryPriorityLow = 2, MemoryPriorityNormal = 5;

    static bool? _efficient;

    /// <summary>Whether Efficiency mode is on for this process (as last set here).</summary>
    public static bool Efficient => _efficient == true;

    /// <summary>Turns Efficiency mode on or off for this process. Cheap to call repeatedly: it acts only on a change.</summary>
    public static bool Set(bool efficient)
    {
        if (_efficient == efficient) return true;
        try
        {
            var speed = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed, StateMask = efficient ? ExecutionSpeed : 0 };
            bool ok = SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref speed, Marshal.SizeOf<PowerThrottlingState>());
            uint priority = efficient ? MemoryPriorityLow : MemoryPriorityNormal;
            SetMemoryPriority(GetCurrentProcess(), ProcessMemoryPriority, ref priority, sizeof(uint));
            if (ok) _efficient = efficient;
            return ok;
        }
        catch (EntryPointNotFoundException) { return false; }
    }

    /// <summary>
    /// Gives memory back after the windows closed: one compacting collection, then the working set is released to
    /// Windows. What the tray loop really uses is paged back in within its next ticks.
    /// </summary>
    public static void Trim()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), -1, -1, 0);
        }
        catch (EntryPointNotFoundException) { }
    }
}
