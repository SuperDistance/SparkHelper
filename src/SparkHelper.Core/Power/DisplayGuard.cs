using System.Runtime.InteropServices;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Power;

/// <summary>
/// Keeps the display on while the GPU is busy. On RTX Spark (driver 32.0.16.2124) turning the screen back on while CUDA
/// saturates the GPU can hang the NVIDIA display driver's monitor power-on call, which Windows turns into bug check 0x19C
/// (WIN32K_POWER_WATCHDOG_TIMEOUT, parameter 0x50 "calling monitor driver to power on"). Three crashes on 2026-11-22
/// followed a lock-screen display-off (30 s) or Modern Standby entry and a wake under full GPU load. Holding a
/// display-required request avoids the screen-off/standby transition while work runs; it is released after the GPU has
/// been idle for a minute.
/// </summary>
public sealed class DisplayGuard : IDisposable
{
    public static readonly TimeSpan Engage = TimeSpan.FromSeconds(5), Release = TimeSpan.FromSeconds(60);
    const uint BusyPct = 40;

    IntPtr _request = IntPtr.Zero;
    DateTime? _busySince, _idleSince;

    public bool Holding { get; private set; }

    /// <summary>Pure decision (testable): should the display be held given this sample?</summary>
    public bool Decide(GpuReading? g, DateTime now, bool enabled)
    {
        if (!enabled || g is null) { _busySince = _idleSince = null; return false; }
        uint util = g.UtilPct ?? 0;
        if (util >= BusyPct) { _idleSince = null; _busySince ??= now; if (now - _busySince >= Engage) return true; return Holding; }
        // Below the busy threshold: release after Release. (An idle RTX Spark often reports 10-15 % utilization from the
        // desktop, so "idle" means "not busy", not "near zero".)
        _busySince = null;
        if (!Holding) return false;
        _idleSince ??= now;
        return now - _idleSince < Release;
    }

    /// <summary>Feeds a sample and holds/releases the power request; returns a status change message or null.</summary>
    public string? Observe(GpuReading? g, DateTime now, bool enabled)
    {
        bool want = Decide(g, now, enabled);
        if (want == Holding) return null;
        Set(want);
        return want ? "GPU busy: keeping the display on (avoids an NVIDIA display-driver crash on screen wake)"
                    : "GPU idle: display can turn off again";
    }

    void Set(bool on)
    {
        if (_request == IntPtr.Zero)
        {
            var reason = new ReasonContext { Version = 0, Flags = 1 /* POWER_REQUEST_CONTEXT_SIMPLE_STRING */,
                Reason = "SparkHelper: GPU busy (prevents display-driver hang on screen wake)" };
            _request = PowerCreateRequest(ref reason);
            if (_request == IntPtr.Zero || _request == new IntPtr(-1)) { _request = IntPtr.Zero; return; }
        }
        bool ok = on ? PowerSetRequest(_request, 0 /* PowerRequestDisplayRequired */) : PowerClearRequest(_request, 0);
        if (ok) Holding = on;
    }

    public void Dispose()
    {
        if (_request == IntPtr.Zero) return;
        if (Holding) PowerClearRequest(_request, 0);
        CloseHandle(_request);
        _request = IntPtr.Zero;
        Holding = false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ReasonContext { public uint Version; public uint Flags; [MarshalAs(UnmanagedType.LPWStr)] public string Reason; }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr PowerCreateRequest(ref ReasonContext context);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool PowerSetRequest(IntPtr request, int type);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool PowerClearRequest(IntPtr request, int type);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
}
