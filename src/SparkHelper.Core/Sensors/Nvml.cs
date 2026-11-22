using System.Text;
using SparkHelper.Core.Native;

namespace SparkHelper.Core.Sensors;

public sealed record GpuReading(
    uint Index, string Name, bool IsNpu,
    double? PowerW, double? PowerAvgW, uint? TempC, uint? ClockMHz, uint? MaxClockMHz,
    uint? UtilPct, ulong? MemTotal, ulong? MemUsed, int? PState, ulong? ClockEventReasons)
{
    public string ReasonsText => ClockEvents.Describe(ClockEventReasons);
}

public static class ClockEvents
{
    static readonly (ulong Bit, string Name)[] Known =
    {
        (0x1, "Idle"), (0x2, "AppClocks"), (0x4, "SwPowerCap"), (0x8, "HwSlowdown"), (0x10, "SyncBoost"),
        (0x20, "SwThermal"), (0x40, "HwThermal"), (0x80, "HwPowerBrake"), (0x100, "DisplayClock"),
        // Not in public nvml.h yet; nvidia-smi on N1X shows "Reliability: Active" exactly when this bit is set.
        (0x400, "Reliability"),
    };

    public static string Describe(ulong? reasons)
    {
        if (reasons is null) return "n/a";
        if (reasons == 0) return "none";
        var names = Known.Where(k => (reasons.Value & k.Bit) != 0).Select(k => k.Name).ToList();
        ulong unknown = reasons.Value & ~Known.Aggregate(0UL, (a, k) => a | k.Bit);
        if (unknown != 0) names.Add($"0x{unknown:X}");
        return string.Join(",", names);
    }
}

/// <summary>NVML access. The N1X exposes two handles: the GPU and the NPU ("DLA-" UUID).</summary>
public static class Nvml
{
    public const uint FieldPowerInstant = 186;   // NVML_FI_DEV_POWER_INSTANT

    static readonly object Lock = new();
    static bool _init;
    static List<(uint Index, IntPtr Handle, string Name, string Uuid)>? _devices;

    public static string? Error { get; private set; }

    public static bool Available { get { lock (Lock) { EnsureInit(); return _init; } } }

    static void EnsureInit()
    {
        if (_init || Error != null) return;
        try
        {
            int rc = NvmlApi.nvmlInit_v2();
            if (rc == NvmlApi.Success) _init = true; else Error = $"nvmlInit_v2 returned {rc}";
        }
        catch (Exception e) { Error = e.Message; }
    }

    public static string? DriverVersion()
    {
        lock (Lock)
        {
            EnsureInit(); if (!_init) return null;
            var buf = new byte[96];
            return NvmlApi.nvmlSystemGetDriverVersion(buf, (uint)buf.Length) == 0 ? Str(buf) : null;
        }
    }

    static string Str(byte[] b) { int n = Array.IndexOf(b, (byte)0); return Encoding.UTF8.GetString(b, 0, n < 0 ? b.Length : n); }

    static List<(uint, IntPtr, string, string)> Devices()
    {
        if (_devices != null) return _devices;
        _devices = new();
        if (NvmlApi.nvmlDeviceGetCount_v2(out uint count) != 0) return _devices;
        for (uint i = 0; i < count; i++)
        {
            if (NvmlApi.nvmlDeviceGetHandleByIndex_v2(i, out var h) != 0) continue;
            var name = new byte[96]; var uuid = new byte[96];
            NvmlApi.nvmlDeviceGetName(h, name, (uint)name.Length);
            NvmlApi.nvmlDeviceGetUUID(h, uuid, (uint)uuid.Length);
            _devices.Add((i, h, Str(name), Str(uuid)));
        }
        return _devices;
    }

    public static IntPtr? GpuHandle()
    {
        lock (Lock) { EnsureInit(); if (!_init) return null; var d = Devices().FirstOrDefault(x => !IsNpu(x.Item3, x.Item4)); return d.Item2 == IntPtr.Zero ? null : d.Item2; }
    }

    static bool IsNpu(string name, string uuid) =>
        uuid.StartsWith("DLA-", StringComparison.OrdinalIgnoreCase) || name.Trim().Equals("NVIDIA NPU", StringComparison.OrdinalIgnoreCase);

    public static double? ReadField(IntPtr h, uint fieldId)
    {
        var arr = new NvmlFieldValue[1];
        arr[0].FieldId = fieldId;
        if (NvmlApi.nvmlDeviceGetFieldValues(h, 1, arr) != 0 || arr[0].NvmlReturn != 0) return null;
        var v = arr[0];
        return v.ValueType switch
        {
            0 => BitConverter.Int64BitsToDouble((long)v.Value),
            1 or 2 => (uint)v.Value,
            3 => v.Value,
            4 => (long)v.Value,
            5 => (int)(uint)v.Value,
            _ => v.Value,
        };
    }

    public static IReadOnlyList<GpuReading> Read()
    {
        lock (Lock)
        {
            EnsureInit();
            if (!_init) return Array.Empty<GpuReading>();
            var list = new List<GpuReading>();
            foreach (var (index, h, name, uuid) in Devices())
            {
                bool npu = IsNpu(name, uuid);
                // The NPU's averaged power sits at 0 W; the instant field carries the real value (all-smi #459).
                double? instant = ReadField(h, FieldPowerInstant) is double mw ? mw / 1000.0 : null;
                double? avg = NvmlApi.nvmlDeviceGetPowerUsage(h, out uint pmw) == 0 ? pmw / 1000.0 : null;
                uint? temp = NvmlApi.nvmlDeviceGetTemperature(h, 0, out uint t) == 0 ? t : null;
                uint? clk = NvmlApi.nvmlDeviceGetClockInfo(h, 0, out uint c) == 0 ? c : null;
                uint? maxClk = NvmlApi.nvmlDeviceGetMaxClockInfo(h, 0, out uint mc) == 0 ? mc : null;
                uint? util = NvmlApi.nvmlDeviceGetUtilizationRates(h, out var u) == 0 ? u.Gpu : null;
                ulong? total = null, used = null;
                if (NvmlApi.nvmlDeviceGetMemoryInfo(h, out var m) == 0 && m.Total > 0) { total = m.Total; used = m.Used; }
                int? ps = NvmlApi.nvmlDeviceGetPerformanceState(h, out int p) == 0 ? p : null;
                list.Add(new GpuReading(index, name, npu, instant ?? avg, avg, temp, clk, maxClk, util, total, used, ps, Reasons(h)));
            }
            return list;
        }
    }

    static ulong? Reasons(IntPtr h)
    {
        try { if (NvmlApi.nvmlDeviceGetCurrentClocksEventReasons(h, out ulong r) == 0) return r; }
        catch (EntryPointNotFoundException) { }
        try { if (NvmlApi.nvmlDeviceGetCurrentClocksThrottleReasons(h, out ulong r) == 0) return r; }
        catch (EntryPointNotFoundException) { }
        return null;
    }
}
