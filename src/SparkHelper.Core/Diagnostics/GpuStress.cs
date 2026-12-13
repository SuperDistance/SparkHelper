using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SparkHelper.Core.Native;

namespace SparkHelper.Core.Diagnostics;

/// <summary>
/// Full GPU load with nothing else installed: a Direct3D 11 compute shader doing arithmetic over a 1024×1024 buffer,
/// on the NVIDIA adapter (or the largest hardware adapter). It holds 16 MB of GPU memory.
///
/// Each dispatch is sized to about 16 ms and three are kept queued, so the GPU never runs dry while this thread
/// sleeps, the desktop still gets its turns, and no dispatch comes near the two-second display-driver timeout.
/// <see cref="Work"/> counts the shader's loop iterations, a throughput measure to compare clock caps and profiles.
///
/// With <c>streamMemory</c> the shader does no arithmetic: it copies one large buffer into another, over and over,
/// so the GPU is limited by memory traffic the way text generation with a local model is. On the tested laptop that
/// kind of work draws far more at the battery than the GPU's own watts show. <see cref="Work"/> then counts the
/// gigabytes read and written.
/// </summary>
public sealed unsafe class GpuStress(bool streamMemory = false) : IDisposable
{
    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, int* levels, uint levelCount,
        uint sdkVersion, IntPtr* device, int* level, IntPtr* context);

    [DllImport("d3dcompiler_47.dll")]
    static extern int D3DCompile(byte* source, nuint length, byte* name, IntPtr defines, IntPtr include, byte* entry, byte* target,
        uint flags1, uint flags2, IntPtr* code, IntPtr* errors);

    const int Side = 1024, Group = 16, Depth = 3;
    const double TargetMs = 16;

    const string Shader = """
        RWStructuredBuffer<float4> data : register(u0);
        cbuffer Params : register(b0) { uint iterations; uint seed; uint side; uint unused; };

        [numthreads(16, 16, 1)]
        void main(uint3 id : SV_DispatchThreadID)
        {
            uint index = id.y * side + id.x;
            float4 v = data[index];
            float4 a = float4(id.x * 0.001f + 1.0f, id.y * 0.001f + 0.5f, (seed & 1023) * 0.01f, 1.0f);
            for (uint k = 0; k < iterations; k++)
            {
                v = v * 0.999f + sin(a + v.yzwx) * cos(v.zwxy * 1.7f) * 0.01f;
                a = a * 1.0001f + frac(v) * 0.001f;
                v += sqrt(abs(a)) * 0.0001f;
            }
            data[index] = v;
        }
        """;

    /// <summary>Elements (float4, 16 bytes) per row of the streamed buffers; a dispatch copies whole rows.</summary>
    const uint StreamWidth = 4096;

    const string StreamShader = """
        RWStructuredBuffer<float4> source : register(u0);
        RWStructuredBuffer<float4> target : register(u1);
        cbuffer Params : register(b0) { uint firstRow; uint fill; uint width; uint unused; };

        [numthreads(16, 16, 1)]
        void main(uint3 id : SV_DispatchThreadID)
        {
            uint index = (firstRow + id.y) * width + id.x;
            if (fill != 0)
            {
                // Touch every page once with real data, so that later reads come from memory and not from a zero page.
                float4 v = float4(index, id.x * 0.5f, id.y, 1.0f);
                source[index] = v;
                target[index] = v.yzwx;
            }
            else target[index] = source[index];
        }
        """;

    struct BufferDesc { public uint ByteWidth; public int Usage; public uint BindFlags, CpuAccessFlags, MiscFlags, StructureByteStride; }
    struct SubresourceData { public IntPtr SysMem; public uint SysMemPitch, SysMemSlicePitch; }
    struct QueryDesc { public int Query; public uint MiscFlags; }

    Thread? _thread;
    volatile bool _run;
    volatile string? _error;
    long _iterations;   // shader loop iterations per thread, summed over completed dispatches

    /// <summary>Name of the adapter under load.</summary>
    public string Adapter { get; private set; } = "";

    /// <summary>Why the load stopped by itself (device lost, driver timeout), or null.</summary>
    public string? Error => _error;

    public bool Running => _thread is { IsAlive: true } && _error is null;

    /// <summary>True when this load streams memory instead of computing.</summary>
    public bool StreamsMemory => streamMemory;

    /// <summary>GPU memory the load holds, in MB.</summary>
    public int MemoryMB { get; private set; } = 16;

    /// <summary>
    /// Work done so far: billions of shader loop iterations, or with <see cref="StreamsMemory"/> gigabytes of memory
    /// traffic (each copied element is 16 bytes read and 16 bytes written).
    /// </summary>
    public double Work => streamMemory
        ? Interlocked.Read(ref _iterations) * (double)StreamWidth * 32 / 1e9
        : Interlocked.Read(ref _iterations) * (double)(Side * Side) / 1e9;

    public void ResetCount() => Interlocked.Exchange(ref _iterations, 0);

    /// <summary>Starts the load. Throws <see cref="InvalidOperationException"/> with the reason when the GPU cannot be loaded.</summary>
    public void Start()
    {
        Stop();
        _error = null;
        _run = true;
        var ready = new ManualResetEventSlim();   // not disposed: the load thread signals it again when it ends
        // The feeder needs almost no CPU time but must get it on time, also next to an all-core CPU load.
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "gpu-stress", Priority = ThreadPriority.Highest };
        _thread.Start();
        ready.Wait(TimeSpan.FromSeconds(30));
        if (_error is string error) { Stop(); throw new InvalidOperationException(error); }
    }

    public void Stop()
    {
        _run = false;
        _thread?.Join(5000);
        _thread = null;
    }

    public void Dispose() => Stop();

    static void** V(IntPtr o) => *(void***)o;
    static void Release(IntPtr o) { if (o != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)V(o)[2])(o); }
    static void Check(int hr, string what) { if (hr < 0) throw new InvalidOperationException($"{what} failed (0x{hr:X8})."); }

    void Run(ManualResetEventSlim ready)
    {
        IntPtr adapter = IntPtr.Zero, device = IntPtr.Zero, ctx = IntPtr.Zero, code = IntPtr.Zero, errors = IntPtr.Zero;
        IntPtr shader = IntPtr.Zero, buffer = IntPtr.Zero, uav = IntPtr.Zero, constants = IntPtr.Zero;
        IntPtr buffer2 = IntPtr.Zero, uav2 = IntPtr.Zero;
        var queries = new IntPtr[Depth];
        void* zeros = null;
        try
        {
            adapter = Dxgi.OpenGpuAdapter(out string name);
            if (adapter == IntPtr.Zero) throw new InvalidOperationException("No hardware GPU found.");
            Adapter = name;

            int level = 0xB000, got;   // feature level 11_0: compute shaders
            Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, &level, 1, 7, &device, &got, &ctx), "Creating the Direct3D device");

            byte[] source = Encoding.ASCII.GetBytes(streamMemory ? StreamShader : Shader);
            int hr;
            fixed (byte* s = source, entry = "main\0"u8, target = "cs_5_0\0"u8)
                hr = D3DCompile(s, (nuint)source.Length, null, IntPtr.Zero, IntPtr.Zero, entry, target, 0x8000, 0, &code, &errors);
            if (hr < 0)
            {
                string detail = errors != IntPtr.Zero
                    ? Marshal.PtrToStringAnsi(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)V(errors)[3])(errors)) ?? "" : "";
                throw new InvalidOperationException($"Compiling the load shader failed (0x{hr:X8}). {detail}".Trim());
            }
            IntPtr bytes = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)V(code)[3])(code);
            nuint length = ((delegate* unmanaged[Stdcall]<IntPtr, nuint>)V(code)[4])(code);
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, nuint, IntPtr, IntPtr*, int>)V(device)[18])(device, bytes, length, IntPtr.Zero, &shader),
                "Creating the compute shader");

            var createBuffer = (delegate* unmanaged[Stdcall]<IntPtr, BufferDesc*, SubresourceData*, IntPtr*, int>)V(device)[3];
            var createView = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)V(device)[8];
            uint streamRows = 0;
            if (streamMemory)
            {
                // Two buffers far larger than any cache. Direct3D caps one buffer at 2 GB at most; take less if refused.
                foreach (uint mb in new uint[] { 1024, 512, 256 })
                {
                    var big = new BufferDesc { ByteWidth = mb << 20, Usage = 0, BindFlags = 0x80, MiscFlags = 0x40, StructureByteStride = 16 };
                    if (createBuffer(device, &big, null, &buffer) < 0) continue;
                    if (createBuffer(device, &big, null, &buffer2) < 0) { Release(buffer); buffer = IntPtr.Zero; continue; }
                    streamRows = (mb << 20) / 16 / StreamWidth;
                    MemoryMB = (int)mb * 2;
                    break;
                }
                if (streamRows == 0) throw new InvalidOperationException("The GPU refused two 256 MB buffers for the memory load.");
                Check(createView(device, buffer, IntPtr.Zero, &uav), "Creating the buffer view");
                Check(createView(device, buffer2, IntPtr.Zero, &uav2), "Creating the buffer view");
            }
            else
            {
                // 1024×1024 float4, readable and writable by the shader (unordered access, structured).
                uint size = Side * Side * 16;
                zeros = NativeMemory.AllocZeroed(size);
                var desc = new BufferDesc { ByteWidth = size, Usage = 0, BindFlags = 0x80, MiscFlags = 0x40, StructureByteStride = 16 };
                var init = new SubresourceData { SysMem = (IntPtr)zeros };
                Check(createBuffer(device, &desc, &init, &buffer), "Creating the work buffer");
                NativeMemory.Free(zeros); zeros = null;
                Check(createView(device, buffer, IntPtr.Zero, &uav), "Creating the buffer view");
            }

            var constantDesc = new BufferDesc { ByteWidth = 16, Usage = 0, BindFlags = 0x4 };
            Check(createBuffer(device, &constantDesc, null, &constants), "Creating the parameter buffer");

            var queryDesc = new QueryDesc { Query = 0 };   // event query: signals when the GPU has finished what was queued before it
            var createQuery = (delegate* unmanaged[Stdcall]<IntPtr, QueryDesc*, IntPtr*, int>)V(device)[24];
            for (int i = 0; i < Depth; i++)
            {
                IntPtr q;
                Check(createQuery(device, &queryDesc, &q), "Creating the completion query");
                queries[i] = q;
            }

            var setShader = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)V(ctx)[69];
            var setViews = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, uint*, void>)V(ctx)[68];
            var setConstants = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)V(ctx)[71];
            var update = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr, void*, uint, uint, void>)V(ctx)[48];
            var dispatch = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, void>)V(ctx)[41];
            var end = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)V(ctx)[28];
            var getData = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, uint, int>)V(ctx)[29];
            var flush = (delegate* unmanaged[Stdcall]<IntPtr, void>)V(ctx)[111];

            setShader(ctx, shader, IntPtr.Zero, 0);
            var views = stackalloc IntPtr[2] { uav, uav2 };
            setViews(ctx, 0, streamMemory ? 2u : 1u, views, null);
            setConstants(ctx, 0, 1, &constants);

            var parameters = stackalloc uint[4];
            if (streamMemory)
            {
                // Fill both buffers in slices of 64 MB, short enough for any GPU; the first copy waits behind them.
                for (uint row = 0; row < streamRows && _run; row += 1024)
                {
                    parameters[0] = row; parameters[1] = 1; parameters[2] = StreamWidth; parameters[3] = 0;
                    update(ctx, constants, 0, IntPtr.Zero, parameters, 0, 0);
                    dispatch(ctx, StreamWidth / Group, Math.Min(1024, streamRows - row) / Group, 1);
                    flush(ctx);
                }
            }

            // Start small and let the calibration grow the dispatch: a slow or clock-capped GPU must not get a long one.
            // "iterations" is the shader's loop count, or with streamMemory the number of rows one dispatch copies.
            uint iterations = streamMemory ? 16u : 8u, seed = 0, firstRow = 0;
            var issued = new uint[Depth];   // iterations of the dispatch in flight in each slot, 0 = none
            int slot = 0, completed = 0;
            bool proven = false;
            var batch = Stopwatch.StartNew();
            while (_run)
            {
                if (issued[slot] != 0)
                {
                    var waited = Stopwatch.StartNew();
                    while (true)
                    {
                        int done = 0;
                        int state = getData(ctx, queries[slot], &done, 4, 0);
                        if (state == 0) break;
                        if (state < 0) throw new InvalidOperationException($"The GPU device was lost during the load (0x{state:X8}).");
                        // The first wait of the memory load also covers filling the buffers.
                        if (waited.Elapsed.TotalSeconds > (proven ? 10 : 30)) throw new InvalidOperationException("The GPU did not finish a dispatch in time.");
                        Thread.Sleep(1);
                    }
                    Interlocked.Add(ref _iterations, issued[slot]);
                    issued[slot] = 0;
                    if (!proven) { proven = true; ready.Set(); }   // the first finished dispatch proves the whole path works
                    if (++completed == 8)
                    {
                        double ms = batch.Elapsed.TotalMilliseconds / completed;
                        completed = 0; batch.Restart();
                        double wanted = iterations * Math.Clamp(TargetMs / Math.Max(ms, 0.25), 0.5, 2);
                        iterations = streamMemory
                            ? Math.Clamp((uint)wanted & ~15u, 16, streamRows)
                            : (uint)Math.Clamp(wanted, 4, 400_000);
                    }
                }
                if (streamMemory)
                {
                    if (firstRow + iterations > streamRows) firstRow = 0;
                    parameters[0] = firstRow; parameters[1] = 0; parameters[2] = StreamWidth; parameters[3] = 0;
                    update(ctx, constants, 0, IntPtr.Zero, parameters, 0, 0);
                    dispatch(ctx, StreamWidth / Group, iterations / Group, 1);
                    firstRow += iterations;
                }
                else
                {
                    parameters[0] = iterations; parameters[1] = seed++; parameters[2] = Side; parameters[3] = 0;
                    update(ctx, constants, 0, IntPtr.Zero, parameters, 0, 0);
                    dispatch(ctx, Side / Group, Side / Group, 1);
                }
                end(ctx, queries[slot]);
                flush(ctx);
                issued[slot] = iterations;
                slot = (slot + 1) % Depth;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            _error = ex is InvalidOperationException ? ex.Message : $"Direct3D is not available here ({ex.Message}).";
        }
        finally
        {
            if (zeros != null) NativeMemory.Free(zeros);
            foreach (var q in queries) Release(q);
            Release(constants); Release(uav2); Release(buffer2); Release(uav); Release(buffer); Release(shader); Release(errors); Release(code);
            Release(ctx); Release(device); Release(adapter);
            ready.Set();
        }
    }
}
