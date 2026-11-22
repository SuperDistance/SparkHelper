using System.Runtime.InteropServices;

namespace SparkHelper.Core.Native;

public sealed record NvApiClockDomain(int PState, int Domain, bool Editable, int DeltaKHz, int DeltaMinKHz, int DeltaMaxKHz, int MinMHz, int MaxMHz)
{
    public bool OffsetAllowed => Editable && (DeltaMinKHz != 0 || DeltaMaxKHz != 0);
    public string DomainName => Domain switch { 0 => "graphics", 4 => "memory", 7 => "processor", 8 => "domain8", _ => $"domain{Domain}" };
}

public sealed record NvApiPstates(bool GlobalEditable, int VoltageDomains, IReadOnlyList<NvApiClockDomain> Clocks)
{
    public bool AnyOffsetAllowed => GlobalEditable && Clocks.Any(c => c.OffsetAllowed);
}

/// <summary>
/// Read-only NVAPI access (native ARM64 build is nvapia64.dll; nvapi64.dll is the x64 one for emulated apps).
/// GetPstates20 reports, per P-state and clock domain, whether the driver lets you edit clocks and in what range;
/// this is what overclocking tools rely on. On driver 621.24 for the N1X the graphics clock is "editable" with a
/// 0..0 kHz range and there are no voltage domains, i.e. offsets/undervolting are locked by driver policy.
/// </summary>
internal static class NvApi
{
    [DllImport("nvapia64.dll", EntryPoint = "nvapi_QueryInterface")] static extern IntPtr QueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumFn([Out] IntPtr[] handles, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int PstatesFn(IntPtr gpu, IntPtr info);

    const uint IdInitialize = 0x0150E828, IdEnumPhysicalGpus = 0xE5AC921F, IdGetPstates20 = 0x6FF81213;
    const int ClockSz = 44, VoltSz = 24, PstateSz = 8 + 8 * ClockSz + 4 * VoltSz, InfoSz = 20 + 16 * PstateSz + 4 + 4 * VoltSz;

    static T? Fn<T>(uint id) where T : Delegate
    {
        var p = QueryInterface(id);
        return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
    }

    public static NvApiPstates? ReadPstates()
    {
        try
        {
            if (Fn<InitFn>(IdInitialize)?.Invoke() != 0) return null;
            var en = Fn<EnumFn>(IdEnumPhysicalGpus); var get = Fn<PstatesFn>(IdGetPstates20);
            if (en is null || get is null) return null;
            var handles = new IntPtr[64];
            if (en(handles, out int n) != 0 || n == 0) return null;

            IntPtr buf = Marshal.AllocHGlobal(InfoSz);
            try
            {
                foreach (int ver in new[] { 3, 2 })
                {
                    for (int i = 0; i < InfoSz; i += 4) Marshal.WriteInt32(buf, i, 0);
                    Marshal.WriteInt32(buf, 0, InfoSz | (ver << 16));
                    if (get(handles[0], buf) != 0) continue;
                    bool global = (Marshal.ReadInt32(buf, 4) & 1) != 0;
                    int nps = Marshal.ReadInt32(buf, 8), ncl = Marshal.ReadInt32(buf, 12), nbv = Marshal.ReadInt32(buf, 16);
                    var clocks = new List<NvApiClockDomain>();
                    for (int p = 0; p < Math.Min(nps, 16); p++)
                    {
                        int b = 20 + p * PstateSz;
                        int pstate = Marshal.ReadInt32(buf, b);
                        bool psEdit = (Marshal.ReadInt32(buf, b + 4) & 1) != 0;
                        for (int c = 0; c < Math.Min(ncl, 8); c++)
                        {
                            int cb = b + 8 + c * ClockSz;
                            clocks.Add(new NvApiClockDomain(pstate, Marshal.ReadInt32(buf, cb),
                                psEdit && (Marshal.ReadInt32(buf, cb + 8) & 1) != 0,
                                Marshal.ReadInt32(buf, cb + 12), Marshal.ReadInt32(buf, cb + 16), Marshal.ReadInt32(buf, cb + 20),
                                Marshal.ReadInt32(buf, cb + 24) / 1000, Marshal.ReadInt32(buf, cb + 28) / 1000));
                        }
                    }
                    return new NvApiPstates(global, nbv, clocks);
                }
                return null;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch (DllNotFoundException) { return null; }
        catch (EntryPointNotFoundException) { return null; }
        catch (BadImageFormatException) { return null; }
    }
}
