using System.Runtime.InteropServices;

namespace SparkHelper.Core.Native;

public sealed record DxgiAdapterInfo(
    string Name, uint VendorId, ulong DedicatedVideoMemory, ulong DedicatedSystemMemory, ulong SharedSystemMemory,
    ulong? LocalBudget, ulong? LocalUsage, ulong? NonLocalBudget, ulong? NonLocalUsage);

/// <summary>
/// Minimal DXGI access through raw vtable calls (no COM interop layer), so it stays
/// trim/AOT friendly. Windows reports the N1X carve-out as "dedicated video memory".
/// </summary>
internal static unsafe class Dxgi
{
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    static readonly Guid IID_IDXGIAdapter3 = new("645967a4-1392-4310-a798-8053ce3e93fd");
    const uint FlagSoftware = 2;

    struct AdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow; public int LuidHigh;
        public uint Flags;
    }

    struct VideoMemoryInfo { public ulong Budget, CurrentUsage, AvailableForReservation, CurrentReservation; }

    static void** Vtbl(IntPtr obj) => *(void***)obj;
    static void Release(IntPtr obj) { if (obj != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtbl(obj)[2])(obj); }

    /// <summary>
    /// The adapter to put a GPU load on: the NVIDIA one, else the hardware adapter with the most dedicated memory.
    /// The caller owns the returned pointer (Release it); zero when there is no hardware adapter.
    /// </summary>
    public static IntPtr OpenGpuAdapter(out string name)
    {
        name = "";
        var iid = IID_IDXGIFactory1;
        if (CreateDXGIFactory1(ref iid, out var factory) < 0) return IntPtr.Zero;
        IntPtr best = IntPtr.Zero;
        (bool Nvidia, nuint Memory) bestRank = default;
        try
        {
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(factory)[12];
            for (uint i = 0; i < 16; i++)
            {
                IntPtr adapter;
                if (enumAdapters1(factory, i, &adapter) < 0) break;
                AdapterDesc1 d;
                var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc1*, int>)Vtbl(adapter)[10];
                if (getDesc1(adapter, &d) < 0 || (d.Flags & FlagSoftware) != 0) { Release(adapter); continue; }
                var rank = (d.VendorId == 0x10DE, d.DedicatedVideoMemory);
                if (best == IntPtr.Zero || rank.CompareTo(bestRank) > 0)
                {
                    Release(best);
                    best = adapter; bestRank = rank; name = new string(d.Description);
                }
                else Release(adapter);
            }
        }
        finally { Release(factory); }
        return best;
    }

    public static List<DxgiAdapterInfo> GetAdapters()
    {
        var result = new List<DxgiAdapterInfo>();
        var iid = IID_IDXGIFactory1;
        if (CreateDXGIFactory1(ref iid, out var factory) < 0) return result;
        try
        {
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Vtbl(factory)[12];
            for (uint i = 0; i < 16; i++)
            {
                IntPtr adapter;
                if (enumAdapters1(factory, i, &adapter) < 0) break;   // DXGI_ERROR_NOT_FOUND ends the list
                try
                {
                    AdapterDesc1 d;
                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc1*, int>)Vtbl(adapter)[10];
                    if (getDesc1(adapter, &d) < 0 || (d.Flags & FlagSoftware) != 0) continue;

                    ulong? lb = null, lu = null, nb = null, nu = null;
                    IntPtr a3;
                    var iid3 = IID_IDXGIAdapter3;
                    var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Vtbl(adapter)[0];
                    if (qi(adapter, &iid3, &a3) >= 0)
                    {
                        try
                        {
                            var query = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, VideoMemoryInfo*, int>)Vtbl(a3)[14];
                            VideoMemoryInfo local, nonLocal;
                            if (query(a3, 0, 0, &local) >= 0) { lb = local.Budget; lu = local.CurrentUsage; }
                            if (query(a3, 0, 1, &nonLocal) >= 0) { nb = nonLocal.Budget; nu = nonLocal.CurrentUsage; }
                        }
                        finally { Release(a3); }
                    }

                    result.Add(new DxgiAdapterInfo(new string(d.Description), d.VendorId,
                        d.DedicatedVideoMemory, d.DedicatedSystemMemory, d.SharedSystemMemory, lb, lu, nb, nu));
                }
                finally { Release(adapter); }
            }
        }
        finally { Release(factory); }
        return result;
    }
}
