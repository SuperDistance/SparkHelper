using System.Runtime.InteropServices;
using SparkHelper.Core.Native;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Tuning;

/// <summary>One read-only capability check: which interface, the driver's answer, and what it means.</summary>
public sealed record ProbeResult(string Interface, string Call, int Status, string StatusText, string Finding);

/// <summary>A point of the GPU's voltage/frequency curve as the driver reports it (read-only).</summary>
public sealed record VfPoint(int Index, int FreqMHz, int VoltageMv);

public enum UndervoltSupport
{
    /// <summary>A core-voltage offset (or V/F curve offsets) with a non-zero range was found. Writes still need validation.</summary>
    Possible,
    /// <summary>The interfaces exist but the driver reports a zero range / no voltage domain: locked by driver policy.</summary>
    LockedByDriver,
    /// <summary>The interfaces are not implemented for this GPU.</summary>
    NotSupported,
}

public sealed record UndervoltReport(
    string? Driver, int? Architecture, IReadOnlyList<ProbeResult> Probes, IReadOnlyList<VfPoint> Curve, double? CoreVoltageMv,
    UndervoltSupport Support, string Verdict, string Alternative);

/// <summary>
/// Read-only discovery of GPU voltage / frequency-offset control on the RTX Spark N1X, using only the GET side of the
/// interfaces Windows undervolting tools use (NVAPI ClkVfPoints*, P-states 2.0, voltage rails, XBAR clock domains via
/// the native ARM64 nvapia64.dll; NVML clock offsets). No SET call exists in this class. Buffers are oversized so a
/// struct-size mismatch cannot overrun memory; the driver answers -9 (incompatible struct version) instead.
/// </summary>
public static class UndervoltProbe
{
    [DllImport("nvapia64.dll", EntryPoint = "nvapi_QueryInterface")] static extern IntPtr QueryInterface(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumFn([Out] IntPtr[] handles, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetFn(IntPtr gpu, IntPtr buf);

    // NVAPI interface IDs (as used by green-curve, simple-nvidia-undervolt and vfctl).
    const uint IdInit = 0x0150E828, IdEnum = 0xE5AC921F, IdArchInfo = 0xD8265D24, IdVfInfo = 0x507B4B59, IdVfStatus = 0x21537AD4,
               IdVfControl = 0x23F1B133, IdVoltRails = 0x465F9BCF, IdVoltBoost = 0x9DF23CA1, IdXbarControl = 0xF58938F5;
    const int Big = 0x20000;

    public static string NvApiStatus(int s) => s switch
    {
        0 => "OK", -1 => "error", -3 => "not implemented", -5 => "invalid argument", -6 => "no NVIDIA device",
        -9 => "incompatible struct version", -104 => "not supported", -137 => "needs elevated privilege",
        int.MinValue => "function not exported", _ => $"NVAPI {s}",
    };

    public static string NvmlStatus(int s) => s switch
    {
        0 => "OK", 2 => "invalid argument", 3 => "not supported", 4 => "no permission", 25 => "argument version mismatch",
        int.MinValue => "function not exported", _ => $"NVML {s}",
    };

    public static UndervoltReport Run()
    {
        var probes = new List<ProbeResult>();
        var curve = new List<VfPoint>();
        int? arch = null;
        double? coreMv = null;
        string? driver = Nvml.Available ? Nvml.DriverVersion() : null;

        IntPtr gpu = IntPtr.Zero;
        try
        {
            if (Fn<InitFn>(IdInit)?.Invoke() is not 0) probes.Add(new("NVAPI", "Initialize", -1, "failed", "nvapia64.dll did not initialize"));
            else if (Fn<EnumFn>(IdEnum) is { } en) { var h = new IntPtr[64]; if (en(h, out int n) == 0 && n > 0) gpu = h[0]; }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            probes.Add(new("NVAPI", "load nvapia64.dll", -1, "unavailable", e.Message));
        }

        if (gpu != IntPtr.Zero)
        {
            // Architecture (GetArchInfo v2, 16 bytes; architecture at +4).
            var (st, buf) = Get(gpu, IdArchInfo, 16, 2);
            if (st == 0) arch = BitConverter.ToInt32(buf!, 4);
            probes.Add(new("NVAPI", "GPU_GetArchInfo v2", st, NvApiStatus(st), st == 0 ? $"architecture 0x{arch:X}" : "–"));

            // P-states 2.0: the classic offset / base-voltage interface.
            var ps = NvApi.ReadPstates();
            if (ps is null) probes.Add(new("NVAPI", "GPU_GetPstates20 v3/v2", -1, "failed", "no answer"));
            else
            {
                var g0 = ps.Clocks.FirstOrDefault(c => c.PState == 0 && c.Domain == 0);
                probes.Add(new("NVAPI", "GPU_GetPstates20 v3/v2", 0, "OK",
                    $"base-voltage (core voltage offset) entries: {ps.VoltageDomains}; P0 graphics editable={g0?.Editable}, " +
                    $"offset range {g0?.DeltaMinKHz / 1000}..{g0?.DeltaMaxKHz / 1000} MHz; global editable={ps.GlobalEditable}"));
            }

            // V/F curve: info (mask), status (points), control (per-point deltas).
            var (si, info) = Get(gpu, IdVfInfo, 6188, 1);
            int maskedPoints = si == 0 ? CountBits(info!, 4, 32) : 0;
            probes.Add(new("NVAPI", "GPU_ClkVfPointsGetInfo v1", si, NvApiStatus(si), si == 0 ? $"{maskedPoints} curve points in mask" : "V/F curve not exposed"));
            if (si == 0)
            {
                var (ss, status) = Get(gpu, IdVfStatus, 7208, 1, info!.AsSpan(4, 32).ToArray());
                if (ss == 0) curve.AddRange(DecodeCurve(status!));
                probes.Add(new("NVAPI", "GPU_ClkVfPointsGetStatus v1", ss, NvApiStatus(ss),
                    ss == 0 ? (curve.Count > 0 ? $"{curve.Count} points, {curve[0].VoltageMv}–{curve[^1].VoltageMv} mV, {curve[0].FreqMHz}–{curve[^1].FreqMHz} MHz" : "no decodable points") : "–"));
                var (sc, ctl) = Get(gpu, IdVfControl, 9248, 1, info!.AsSpan(4, 32).ToArray());
                probes.Add(new("NVAPI", "GPU_ClkVfPointsGetControl v1", sc, NvApiStatus(sc), sc == 0 ? $"per-point offsets present (non-zero: {CountNonZeroDeltas(ctl!)})" : "–"));
            }

            // Core voltage telemetry (ClientVoltRailsGetStatus v1, 76 bytes; µV at +0x28).
            var (sv, rails) = Get(gpu, IdVoltRails, 76, 1);
            if (sv == 0) { int uv = BitConverter.ToInt32(rails!, 0x28); if (uv is > 300_000 and < 1_500_000) coreMv = uv / 1000.0; }
            probes.Add(new("NVAPI", "GPU_ClientVoltRailsGetStatus v1", sv, NvApiStatus(sv), coreMv is double mv ? $"core voltage {mv:0.0} mV" : sv == 0 ? "no plausible value" : "core voltage not readable"));

            var (sb, _) = Get(gpu, IdVoltBoost, 40, 1);
            probes.Add(new("NVAPI", "GPU_ClientVoltRailsGetControl (voltage boost %) v1", sb, NvApiStatus(sb), sb == 0 ? "answered (legacy voltage-boost %, not an offset)" : "–"));

            // XBAR / MSVDD (separate rail; NOT GPU core voltage). Read-only GET with the pinned v2 schema.
            var (sx, _) = GetRaw(gpu, IdXbarControl, 0x000261A4, 0x13000);
            probes.Add(new("NVAPI", "XBAR ClkDomains GetControl (MSVDD, not core)", sx, NvApiStatus(sx), sx == 0 ? "schema 0x261A4 answered (XBAR/MSVDD rail; not a core undervolt)" : "–"));
        }

        // NVML offset interfaces.
        if (Nvml.GpuHandle() is IntPtr h2)
        {
            int r = Try(() => NvmlApi.nvmlDeviceGetGpcClkMinMaxVfOffset(h2, out int lo, out int hi) is var rc && rc == 0 ? (rc, $"{lo}..{hi} MHz") : (rc, "–"), out string f1);
            probes.Add(new("NVML", "nvmlDeviceGetGpcClkMinMaxVfOffset", r, NvmlStatus(r), f1));
            r = Try(() => ClockOffsets(h2), out string f2);
            probes.Add(new("NVML", "nvmlDeviceGetClockOffsets (graphics, P0)", r, NvmlStatus(r), f2));
            r = Try(() => NvmlApi.nvmlDeviceGetMinMaxClockOfPState(h2, 0, 0, out uint mn, out uint mx) is var rc && rc == 0 ? (rc, $"P0 graphics {mn}..{mx} MHz (locked-clock range)") : (rc, "–"), out string f3);
            probes.Add(new("NVML", "nvmlDeviceGetMinMaxClockOfPState", r, NvmlStatus(r), f3));
            r = Try(() => NvmlApi.nvmlDeviceGetPowerManagementLimitConstraints(h2, out uint a, out uint b) is var rc && rc == 0 ? (rc, $"{a / 1000}..{b / 1000} W") : (rc, "–"), out string f4);
            probes.Add(new("NVML", "nvmlDeviceGetPowerManagementLimitConstraints", r, NvmlStatus(r), f4));
        }

        var (support, verdict, alt) = Judge(probes, curve);
        return new(driver, arch, probes, curve, coreMv, support, verdict, alt);
    }

    static IntPtr _gpu;

    /// <summary>GPU core voltage in mV (NVAPI ClientVoltRailsGetStatus, read-only), or null when not readable.</summary>
    public static double? ReadCoreMv()
    {
        try
        {
            if (_gpu == IntPtr.Zero)
            {
                if (Fn<InitFn>(IdInit)?.Invoke() is not 0 || Fn<EnumFn>(IdEnum) is not { } en) return null;
                var h = new IntPtr[64];
                if (en(h, out int n) != 0 || n == 0) return null;
                _gpu = h[0];
            }
            var (st, rails) = Get(_gpu, IdVoltRails, 76, 1);
            if (st != 0) { _gpu = IntPtr.Zero; return null; }   // e.g. after a driver reset: re-enumerate next time
            int uv = BitConverter.ToInt32(rails!, 0x28);
            return uv is > 300_000 and < 1_500_000 ? uv / 1000.0 : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return null; }
    }

    /// <summary>Lowest voltage on the curve at which the GPU reaches <paramref name="mhz"/> (the firmware's own operating point).</summary>
    public static int? CurveVoltageFor(IReadOnlyList<VfPoint> curve, double mhz) =>
        curve.FirstOrDefault(p => p.FreqMHz >= mhz)?.VoltageMv;

    /// <summary>Pure verdict from the probe results (unit-tested).</summary>
    public static (UndervoltSupport, string, string) Judge(IReadOnlyList<ProbeResult> probes, IReadOnlyList<VfPoint> curve)
    {
        const string alt = "Supported alternative: the GPU clock cap (NVML locked clocks), which keeps the GPU on a lower " +
                           "voltage point of the firmware's own curve. It is an efficiency trade (lower clock), not an undervolt at the same clock.";
        bool vfControl = probes.Any(p => p.Call.StartsWith("GPU_ClkVfPointsGetControl") && p.Status == 0);
        bool pstateVolt = probes.Any(p => p.Call.StartsWith("GPU_GetPstates20") && p.Status == 0 && !p.Finding.Contains("entries: 0"));
        bool offsetRange = probes.Any(p => p.Call.StartsWith("GPU_GetPstates20") && p.Status == 0 && !p.Finding.Contains("offset range 0..0"))
                        || probes.Any(p => p.Call.StartsWith("nvmlDeviceGetGpcClkMinMaxVfOffset") && p.Status == 0 && p.Finding != "0..0 MHz")
                        || probes.Any(p => p.Call.StartsWith("nvmlDeviceGetClockOffsets") && p.Status == 0 && !p.Finding.Contains("range 0..0"));
        if (pstateVolt || (vfControl && curve.Count > 1 && offsetRange))
            return (UndervoltSupport.Possible, "The driver exposes a writable-looking voltage or V/F-curve range. Writes still need approval, readback and correctness validation.", alt);
        bool anyAnswer = probes.Any(p => p.Status == 0 && (p.Call.StartsWith("GPU_GetPstates20") || p.Call.StartsWith("GPU_ClkVfPoints") || p.Call.StartsWith("nvmlDeviceGetClockOffsets")));
        return anyAnswer
            ? (UndervoltSupport.LockedByDriver, "Undervolting is unavailable: the driver reports no core-voltage domain and a 0..0 clock-offset range, and does not expose the V/F curve for editing. Voltage is firmware/driver-managed on N1X.", alt)
            : (UndervoltSupport.NotSupported, "Undervolting is unavailable: the voltage / clock-offset interfaces are not implemented for this GPU.", alt);
    }

    static IReadOnlyList<VfPoint> DecodeCurve(byte[] b)
    {
        // vuplea layout: entries at 0x40, stride 28: +8 frequency (kHz), +12 voltage (µV). Stop at implausible/non-ascending.
        var pts = new List<VfPoint>();
        int lastMv = 0;
        for (int i = 0; i < 255 && 0x40 + i * 28 + 16 <= b.Length; i++)
        {
            int o = 0x40 + i * 28;
            int khz = BitConverter.ToInt32(b, o + 8), uv = BitConverter.ToInt32(b, o + 12);
            int mv = uv / 1000;
            if (mv is < 300 or > 1300 || khz <= 0 || mv < lastMv) break;
            pts.Add(new(i, khz / 1000, mv));
            lastMv = mv;
        }
        return pts;
    }

    static int CountBits(byte[] b, int off, int len) { int n = 0; for (int i = 0; i < len; i++) n += System.Numerics.BitOperations.PopCount(b[off + i]); return n; }

    static int CountNonZeroDeltas(byte[] b)
    {
        int n = 0;
        for (int i = 0; 0x64 + i * 36 + 0x1C <= b.Length && i < 255; i++) if (BitConverter.ToInt32(b, 0x64 + i * 36 + 0x18) != 0) n++;
        return n;
    }

    static (int, string) ClockOffsets(IntPtr h)
    {
        var buf = new byte[24];
        BitConverter.GetBytes(24 | (1 << 24)).CopyTo(buf, 0);   // nvmlClockOffset_v1: version = size | 1<<24
        BitConverter.GetBytes(0).CopyTo(buf, 4);                 // NVML_CLOCK_GRAPHICS
        BitConverter.GetBytes(0).CopyTo(buf, 8);                 // P0
        int rc = NvmlApi.nvmlDeviceGetClockOffsets(h, buf);
        return rc == 0
            ? (rc, $"current {BitConverter.ToInt32(buf, 12)} MHz, range {BitConverter.ToInt32(buf, 16)}..{BitConverter.ToInt32(buf, 20)} MHz")
            : (rc, "–");
    }

    static int Try(Func<(int Rc, string Finding)> f, out string finding)
    {
        try { var (rc, fi) = f(); finding = fi; return rc; }
        catch (EntryPointNotFoundException) { finding = "not exported by this nvml.dll"; return int.MinValue; }
    }

    static T? Fn<T>(uint id) where T : Delegate
    {
        var p = QueryInterface(id);
        return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
    }

    static (int, byte[]?) Get(IntPtr gpu, uint id, int size, int ver, byte[]? mask = null) =>
        GetRaw(gpu, id, (uint)(size | (ver << 16)), size, mask);

    /// <summary>GET call with a zeroed, oversized buffer; the first word is the struct version, an optional mask at +4.</summary>
    static (int, byte[]?) GetRaw(IntPtr gpu, uint id, uint versionWord, int size, byte[]? mask = null)
    {
        if (Fn<GetFn>(id) is not { } fn) return (int.MinValue, null);
        IntPtr p = Marshal.AllocHGlobal(Math.Max(Big, size));
        try
        {
            for (int i = 0; i < Math.Max(Big, size); i += 4) Marshal.WriteInt32(p, i, 0);
            Marshal.WriteInt32(p, 0, unchecked((int)versionWord));
            if (mask is not null) Marshal.Copy(mask, 0, p + 4, mask.Length);
            int st = fn(gpu, p);
            var outBuf = new byte[size];
            if (st == 0) Marshal.Copy(p, outBuf, 0, size);
            return (st, st == 0 ? outBuf : null);
        }
        finally { Marshal.FreeHGlobal(p); }
    }
}
