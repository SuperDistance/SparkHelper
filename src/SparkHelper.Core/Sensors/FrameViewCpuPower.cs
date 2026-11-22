using System.Runtime.InteropServices;

namespace SparkHelper.Core.Sensors;

/// <summary>
/// CPU power from the NVIDIA FrameView SDK that ships with the NVIDIA driver (<c>System32\FvSDK_arm64.dll</c>).
/// On Windows on Arm it reports E-core and P-core power without admin rights or an NVIDIA app window.
/// The SDK starts its service and helper processes for an open session and stops them when the session closes, so a
/// session runs only while <see cref="Active"/> is set (window, hover ball or CSV log showing watts).
/// </summary>
/// <remarks>
/// The DLL exports one function, <c>fv_QueryInterface(index)</c>, returning the functions declared in the public
/// <c>FvSDK.h</c> by table index (the order NVIDIA's static FvSDK loader uses). All calls run on one worker thread.
/// </remarks>
internal sealed unsafe class FrameViewCpuPower : IDisposable
{
    public const string Source = "NVIDIA FrameView";
    const uint CpuPwrMetric = 0xBB272534;              // FvMetricType::eCPUPwr
    const uint FvSuccess = 0, FvMoreData = 2, FvNoData = 3, FvInsufficientBuffer = 0x10, FvSessionInProgress = 0x14;
    // FrameView sometimes delivers no new CPU sample for a few seconds (seen under GPU load); keep the last reading
    // that long instead of flashing "watts unavailable".
    const int PollMs = 1000, RetryMs = 30_000, StaleMs = 10_000, MaxSamples = 4096;

    // fv_QueryInterface indices.
    enum Fn { CreateSession = 0, DestroySession = 1, EnableMetrics = 2, SampleData = 3, ReadData = 4, StartSession = 5,
              StopSession = 6, Init = 7, Deinit = 8, Count = 9 }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CpuPwrV1
    {
        public uint BaseVersion;     // BaseMetric_v1
        public ulong Timestamp;      // QPC
        public uint Version;         // CPUPwr_v1
        public double PackageW;      // desktop only
        public double ECoreW;        // Windows on Arm only
        public double PCoreW;        // Windows on Arm only
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SamplesV1
    {
        public uint Version;
        public uint Type;
        public nuint NumSamples;
        public void* Data;
    }

    static uint Ver<T>(uint v) where T : unmanaged => (uint)sizeof(T) | (v << 16);   // MAKE_FVSDK_VERSION

    readonly Thread _worker;
    readonly AutoResetEvent _wake = new(false);
    readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool _active, _disposed;
    volatile string _status = "NVIDIA FrameView idle";
    volatile Timed? _current;
    sealed record Timed(CpuPowerReading Reading, long At);

    IntPtr* _fn;          // function table (unmanaged, process lifetime)
    IntPtr _session;
    bool _initialized;
    ulong _lastTimestamp;

    public FrameViewCpuPower(bool active)
    {
        _active = active;
        _worker = new Thread(Run) { IsBackground = true, Name = "FrameView CPU power" };
        _worker.Start();
    }

    /// <summary>Open a FrameView session while true; close it (and let NVIDIA's helpers exit) while false.</summary>
    public bool Active
    {
        get => _active;
        set { if (_active == value) return; _active = value; _wake.Set(); }
    }

    /// <summary>True when the SDK is missing or the last session could not start (use another source).</summary>
    public bool Broken { get; private set; }

    public CpuPowerReading? Reading => _current is { } t && Environment.TickCount64 - t.At <= StaleMs ? t.Reading : null;

    public string Status => Reading is not null ? "NVIDIA FrameView reporting" : _status;

    /// <summary>Completes on the first reading, when the SDK cannot start, or after <paramref name="timeout"/>.</summary>
    public Task WaitAsync(TimeSpan timeout) =>
        _ready.Task.WaitAsync(timeout).ContinueWith(static _ => { }, TaskScheduler.Default);   // timeout is not an error

    /// <summary>Average the new valid samples of one read. E+P core power on WoA, package power on desktop.</summary>
    internal static CpuPowerReading? Combine(ReadOnlySpan<CpuPwrV1> samples, ref ulong lastTimestamp)
    {
        double e = 0, p = 0, pkg = 0; int cores = 0, packages = 0;
        ulong newest = lastTimestamp;
        foreach (var s in samples)
        {
            if (s.Timestamp != 0 && s.Timestamp <= lastTimestamp) continue;   // already seen
            if (s.Timestamp > newest) newest = s.Timestamp;
            if (Valid(s.ECoreW) && Valid(s.PCoreW) && s.ECoreW + s.PCoreW > 0) { e += s.ECoreW; p += s.PCoreW; cores++; }
            else if (Valid(s.PackageW) && s.PackageW > 0) { pkg += s.PackageW; packages++; }
        }
        lastTimestamp = newest;
        if (cores > 0)
            return new(Math.Round((e + p) / cores, 3), "CPU cores")
            { Source = Source, PCoreWatts = Math.Round(p / cores, 3), ECoreWatts = Math.Round(e / cores, 3) };
        return packages > 0 ? new(Math.Round(pkg / packages, 3), "CPU package") { Source = Source } : null;

        static bool Valid(double w) => double.IsFinite(w) && w >= 0 && w < 1000;
    }

    void Run()
    {
        long retryAt = 0;
        while (!_disposed)
        {
            if (!_active)
            {
                Close();
                Deinit();   // release the SDK too, so FvSvc can stop when no other client (e.g. the NVIDIA app) uses it
                _status = "NVIDIA FrameView idle";
                _wake.WaitOne();
                continue;
            }
            if (_session == IntPtr.Zero)
            {
                long wait = retryAt - Environment.TickCount64;
                if (wait > 0) { _wake.WaitOne((int)Math.Min(wait, int.MaxValue)); continue; }
                if (!Open()) { retryAt = Environment.TickCount64 + RetryMs; _ready.TrySetResult(); if (_fn == null) return; continue; }
            }
            if (!Poll()) { Close(); retryAt = Environment.TickCount64 + 5_000; }
            _wake.WaitOne(PollMs);
        }
        Close();
        Deinit();
    }

    // NVIDIA's loader pairs init (on Initialize) with deinit (on Shutdown); the DLL itself stays loaded.
    void Deinit()
    {
        if (!_initialized) return;
        Call0(Fn.Deinit);
        _initialized = false;
    }

    bool Open()
    {
        if (_fn == null && !Load()) { Broken = true; return false; }
        if (!_initialized) { Call0(Fn.Init); _initialized = true; }
        IntPtr s;
        uint st = ((delegate* unmanaged[Cdecl]<IntPtr*, uint>)_fn[(int)Fn.CreateSession])(&s);
        if (st != FvSuccess || s == IntPtr.Zero) return Fail("create session", st);
        _session = s;
        uint metric = CpuPwrMetric;
        st = ((delegate* unmanaged[Cdecl]<IntPtr, uint*, uint, uint>)_fn[(int)Fn.EnableMetrics])(s, &metric, 1);
        if (st != FvSuccess) { Close(); return Fail("enable CPU power", st); }
        st = Call1(Fn.StartSession, s);
        if (st != FvSuccess && st != FvSessionInProgress) { Close(); return Fail("start session", st); }
        _lastTimestamp = 0;
        _status = "waiting for NVIDIA FrameView samples";
        Broken = false;
        return true;
    }

    bool Load()
    {
        string dll = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "FvSDK_arm64.dll" : "FvSDK_x64.dll";
        // System32 only: it is where the driver installs the signed SDK and only administrators can write there.
        IntPtr module = LoadLibraryExW(dll, IntPtr.Zero, LoadLibrarySearchSystem32);
        if (module == IntPtr.Zero) { _status = $"NVIDIA FrameView SDK not found ({dll} is installed with the NVIDIA driver)"; return false; }
        var qi = (delegate* unmanaged[Cdecl]<uint, IntPtr>)GetProcAddress(module, "fv_QueryInterface");
        if (qi == null) { _status = "NVIDIA FrameView SDK has no fv_QueryInterface"; return false; }
        var fn = (IntPtr*)NativeMemory.AllocZeroed((nuint)Fn.Count, (nuint)sizeof(IntPtr));
        for (int i = 0; i < (int)Fn.Count; i++)
        {
            fn[i] = qi((uint)i);
            if (fn[i] == IntPtr.Zero) { NativeMemory.Free(fn); _status = $"NVIDIA FrameView SDK function {i} missing"; return false; }
        }
        _fn = fn;
        return true;
    }

    bool Poll()
    {
        uint st = ((delegate* unmanaged[Cdecl]<IntPtr, uint, uint>)_fn[(int)Fn.SampleData])(_session, 0 /* DONOTWAIT */);
        if (st != FvSuccess && st != FvNoData) return Fail("sample", st);

        var req = new SamplesV1 { Version = Ver<SamplesV1>(1), Type = CpuPwrMetric };
        var read = (delegate* unmanaged[Cdecl]<IntPtr, SamplesV1*, uint, uint>)_fn[(int)Fn.ReadData];
        st = read(_session, &req, 1);
        if (st != FvSuccess && st != FvMoreData && st != FvInsufficientBuffer && st != FvNoData) return Fail("read", st);
        int n = (int)Math.Min(req.NumSamples, (nuint)MaxSamples);
        if (n == 0) return true;

        var buf = new CpuPwrV1[n];
        for (int i = 0; i < n; i++) { buf[i].BaseVersion = 16 | (1u << 16); buf[i].Version = Ver<CpuPwrV1>(1); }
        fixed (CpuPwrV1* p = buf)
        {
            req.NumSamples = (nuint)n;
            req.Data = p;
            st = read(_session, &req, 1);
        }
        if (st != FvSuccess && st != FvMoreData) return Fail("read", st);
        n = (int)Math.Min(req.NumSamples, (nuint)n);
        if (Combine(buf.AsSpan(0, n), ref _lastTimestamp) is { } reading)
        {
            _current = new(reading, Environment.TickCount64);
            _ready.TrySetResult();
        }
        return true;
    }

    bool Fail(string step, uint status)
    {
        _status = $"NVIDIA FrameView {step} failed (status 0x{status:X})";
        Broken = true;
        return false;
    }

    void Close()
    {
        if (_session == IntPtr.Zero) return;
        Call1(Fn.StopSession, _session);
        Call1(Fn.DestroySession, _session);
        _session = IntPtr.Zero;
        _current = null;
    }

    uint Call0(Fn f) => ((delegate* unmanaged[Cdecl]<uint>)_fn[(int)f])();
    uint Call1(Fn f, IntPtr session) => ((delegate* unmanaged[Cdecl]<IntPtr, uint>)_fn[(int)f])(session);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wake.Set();
        _worker.Join(TimeSpan.FromSeconds(3));
    }

    const uint LoadLibrarySearchSystem32 = 0x800;
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryExW(string name, IntPtr file, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true)]
    static extern IntPtr GetProcAddress(IntPtr module, string name);
}
