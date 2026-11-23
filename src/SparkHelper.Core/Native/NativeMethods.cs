using System.Runtime.InteropServices;

namespace SparkHelper.Core.Native;

// ---------------------------------------------------------------- NVML
// nvml.dll ships with the NVIDIA driver in System32 (ARM64 build on RTX Spark).
internal static class NvmlApi
{
    const string Dll = "nvml.dll";
    public const int Success = 0;
    public const int ErrorNotSupported = 3;

    [DllImport(Dll)] public static extern int nvmlInit_v2();
    [DllImport(Dll)] public static extern int nvmlShutdown();
    [DllImport(Dll)] public static extern int nvmlSystemGetDriverVersion(byte[] version, uint length);
    [DllImport(Dll)] public static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport(Dll)] public static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport(Dll)] public static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
    [DllImport(Dll)] public static extern int nvmlDeviceGetUUID(IntPtr device, byte[] uuid, uint length);
    [DllImport(Dll)] public static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);
    [DllImport(Dll)] public static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport(Dll)] public static extern int nvmlDeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts);
    [DllImport(Dll)] public static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);
    [DllImport(Dll)] public static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization util);
    [DllImport(Dll)] public static extern int nvmlDeviceGetClockInfo(IntPtr device, int clockType, out uint mhz);
    [DllImport(Dll)] public static extern int nvmlDeviceGetMaxClockInfo(IntPtr device, int clockType, out uint mhz);
    [DllImport(Dll)] public static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);
    [DllImport(Dll)] public static extern int nvmlDeviceGetPerformanceState(IntPtr device, out int pstate);
    [DllImport(Dll)] public static extern int nvmlDeviceGetCurrentClocksEventReasons(IntPtr device, out ulong reasons);
    [DllImport(Dll)] public static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);
    [DllImport(Dll)] public static extern int nvmlDeviceGetFieldValues(IntPtr device, int count, [In, Out] NvmlFieldValue[] values);
    [DllImport(Dll)] public static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
    [DllImport(Dll)] public static extern int nvmlDeviceGetMinMaxClockOfPState(IntPtr device, int clockType, int pstate, out uint minMHz, out uint maxMHz);
    // Admin only. The one GPU tuning control the N1X driver accepts (power limit / VF offsets are NotSupported).
    [DllImport(Dll)] public static extern int nvmlDeviceSetGpuLockedClocks(IntPtr device, uint minMHz, uint maxMHz);
    [DllImport(Dll)] public static extern int nvmlDeviceResetGpuLockedClocks(IntPtr device);
    [DllImport(Dll)] public static extern int nvmlDeviceGetPowerManagementLimitConstraints(IntPtr device, out uint minMw, out uint maxMw);
    [DllImport(Dll)] public static extern int nvmlDeviceGetGpcClkMinMaxVfOffset(IntPtr device, out int minOffset, out int maxOffset);
    /// <summary>nvmlClockOffset_v1 (24 bytes: version, type, pstate, offset, min, max; MHz). Read-only use.</summary>
    [DllImport(Dll)] public static extern int nvmlDeviceGetClockOffsets(IntPtr device, [In, Out] byte[] info);
}

[StructLayout(LayoutKind.Sequential)] internal struct NvmlUtilization { public uint Gpu; public uint Memory; }
[StructLayout(LayoutKind.Sequential)] internal struct NvmlMemory { public ulong Total; public ulong Free; public ulong Used; }

[StructLayout(LayoutKind.Sequential)]
internal struct NvmlFieldValue
{
    public uint FieldId;
    public uint ScopeId;
    public long Timestamp;
    public long LatencyUsec;
    public int ValueType;   // 0 double, 1 uint, 2 ulong(32-bit on Windows), 3 ulonglong, 4 slonglong, 5 sint
    public int NvmlReturn;
    public ulong Value;     // 8-byte union
}

// ---------------------------------------------------------------- PDH
internal static class PdhApi
{
    public const uint FmtDouble = 0x00000200;
    public const uint FmtNoCap100 = 0x00008000;
    public const uint MoreData = 0x800007D2;

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] public static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] public static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] public static extern uint PdhAddCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll")] public static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] public static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhFmtCounterValue value);
    [DllImport("pdh.dll")] public static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr items);
    [DllImport("pdh.dll")] public static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] public static extern uint PdhExpandWildCardPathW(string? dataSource, string wildCardPath, [Out] char[]? pathList, ref uint pathListLength, uint flags);
}

[StructLayout(LayoutKind.Explicit)]
internal struct PdhFmtCounterValue
{
    [FieldOffset(0)] public uint CStatus;
    [FieldOffset(8)] public double DoubleValue;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PdhFmtCounterItem
{
    public IntPtr Name;
    public PdhFmtCounterValue Value;
}

// ---------------------------------------------------------------- Power / kernel
internal static class Win32
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SystemBatteryState
    {
        public byte AcOnLine, BatteryPresent, Charging, Discharging, Spare1, Spare2, Spare3, Tag;
        public uint MaxCapacity, RemainingCapacity;   // mWh
        public int Rate;                              // mW, negative while discharging
        public uint EstimatedTime, DefaultAlert1, DefaultAlert2;
    }

    public const int SystemBatteryStateLevel = 5;

    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalKb);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetSystemCpuSetInformation(IntPtr info, uint length, out uint returned, IntPtr process, uint flags);
    [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] public static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);
    [DllImport("kernel32.dll")] public static extern IntPtr LocalFree(IntPtr mem);

    [DllImport("powrprof.dll")] public static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputLength, out SystemBatteryState output, uint outputLength);
    [DllImport("powrprof.dll")] public static extern uint PowerGetActiveScheme(IntPtr rootKey, out IntPtr schemeGuid);
    [DllImport("powrprof.dll")] public static extern uint PowerSetActiveScheme(IntPtr rootKey, ref Guid scheme);
    [DllImport("powrprof.dll")] public static extern uint PowerReadACValueIndex(IntPtr rootKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] public static extern uint PowerReadDCValueIndex(IntPtr rootKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] public static extern uint PowerWriteACValueIndex(IntPtr rootKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] public static extern uint PowerWriteDCValueIndex(IntPtr rootKey, ref Guid scheme, ref Guid subGroup, ref Guid setting, uint value);
    // Undocumented but stable since Windows 10 1709; this is what the Settings "Power mode" slider calls.
    // NOTE: the GUID is passed by pointer (REFGUID). G-Helper declares it by value, which only works on x64
    // because x64 passes 16-byte structs via a hidden pointer anyway; on ARM64 by-value crashes (0xC0000005).
    [DllImport("powrprof.dll")] public static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);
    [DllImport("powrprof.dll")] public static extern uint PowerSetActiveOverlayScheme(ref Guid overlay);
}
