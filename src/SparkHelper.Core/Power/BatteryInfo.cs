using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SparkHelper.Core.Power;

public sealed record BatteryHealth(string Chemistry, double DesignWh, double FullChargeWh, int Cycles)
{
    /// <summary>Full-charge capacity as % of design (100 = new).</summary>
    public double HealthPct => DesignWh > 0 ? Math.Min(100, FullChargeWh / DesignWh * 100) : 0;
}

/// <summary>Battery static information from the Windows battery class driver (IOCTL_BATTERY_QUERY_INFORMATION; no admin).</summary>
public static class BatteryInfo
{
    static readonly Guid GuidDevclassBattery = new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
    const int DIGCF_PRESENT = 2, DIGCF_DEVICEINTERFACE = 0x10;
    const uint IOCTL_BATTERY_QUERY_TAG = 0x294040, IOCTL_BATTERY_QUERY_INFORMATION = 0x294044;

    [StructLayout(LayoutKind.Sequential)] struct SpDeviceInterfaceData { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct BatteryQueryInformation { public uint BatteryTag; public int InformationLevel; public int AtRate; }
    [StructLayout(LayoutKind.Sequential)]
    struct BatteryInformationStruct
    {
        public uint Capabilities; public byte Technology, R1, R2, R3;
        public uint Chemistry;   // 4 ASCII chars
        public uint DesignedCapacity, FullChargedCapacity, DefaultAlert1, DefaultAlert2, CriticalBias, CycleCount;
    }

    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hwnd, int flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, int index, ref SpDeviceInterfaceData d);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SpDeviceInterfaceData d, IntPtr detail, int size, out int required, IntPtr info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref uint inBuf, int inSize, out uint outBuf, int outSize, out int ret, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref BatteryQueryInformation inBuf, int inSize, out BatteryInformationStruct outBuf, int outSize, out int ret, IntPtr ov);

    public static BatteryHealth? Read()
    {
        var g = GuidDevclassBattery;
        IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == new IntPtr(-1)) return null;
        try
        {
            var did = new SpDeviceInterfaceData { cbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
            if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, 0, ref did)) return null;
            SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out int size, IntPtr.Zero);
            IntPtr detail = Marshal.AllocHGlobal(size);
            string path;
            try
            {
                Marshal.WriteInt32(detail, 8);   // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W on 64-bit
                if (!SetupDiGetDeviceInterfaceDetail(set, ref did, detail, size, out _, IntPtr.Zero)) return null;
                path = Marshal.PtrToStringUni(detail + 4) ?? "";
            }
            finally { Marshal.FreeHGlobal(detail); }

            using var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (h.IsInvalid) return null;
            uint wait = 0;
            if (!DeviceIoControl(h, IOCTL_BATTERY_QUERY_TAG, ref wait, 4, out uint tag, 4, out _, IntPtr.Zero) || tag == 0) return null;
            var q = new BatteryQueryInformation { BatteryTag = tag, InformationLevel = 0 };   // BatteryInformation
            if (!DeviceIoControl(h, IOCTL_BATTERY_QUERY_INFORMATION, ref q, Marshal.SizeOf<BatteryQueryInformation>(), out var bi, Marshal.SizeOf<BatteryInformationStruct>(), out _, IntPtr.Zero)) return null;
            string chem = new(BitConverter.GetBytes(bi.Chemistry).Select(b => b is >= 32 and < 127 ? (char)b : ' ').ToArray());
            return new BatteryHealth(chem.Trim(), bi.DesignedCapacity / 1000.0, bi.FullChargedCapacity / 1000.0, (int)bi.CycleCount);
        }
        catch { return null; }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }
}
