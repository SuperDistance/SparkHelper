using System.Runtime.InteropServices;
using SparkHelper.Core.Native;

namespace SparkHelper.Core.Sensors;

public sealed record LogicalCpu(int Group, int Index, int CoreIndex, int EfficiencyClass);

/// <summary>
/// Core layout from GetSystemCpuSetInformation, as NVIDIA's porting guide recommends
/// (the N1X interleaves E and P cores, so never assume an order).
/// Higher EfficiencyClass = more performant core (Cortex-X925); lower = Cortex-A725.
/// </summary>
public static class CpuTopology
{
    static IReadOnlyList<LogicalCpu>? _cpus;

    public static IReadOnlyList<LogicalCpu> Cpus => _cpus ??= Load();

    public static IEnumerable<LogicalCpu> PerformanceCores => Cpus.Where(c => c.EfficiencyClass == MaxClass);
    public static IEnumerable<LogicalCpu> EfficiencyCores => Cpus.Where(c => c.EfficiencyClass != MaxClass);
    static int MaxClass => Cpus.Count == 0 ? 0 : Cpus.Max(c => c.EfficiencyClass);
    public static bool IsHybrid => Cpus.Select(c => c.EfficiencyClass).Distinct().Count() > 1;

    static IReadOnlyList<LogicalCpu> Load()
    {
        var list = new List<LogicalCpu>();
        Win32.GetSystemCpuSetInformation(IntPtr.Zero, 0, out uint needed, IntPtr.Zero, 0);
        if (needed == 0) return list;
        IntPtr buf = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!Win32.GetSystemCpuSetInformation(buf, needed, out uint got, IntPtr.Zero, 0)) return list;
            int off = 0;
            while (off < got)
            {
                int size = Marshal.ReadInt32(buf, off);
                int type = Marshal.ReadInt32(buf, off + 4);
                if (size <= 0) break;
                if (type == 0) // CpuSetInformation
                {
                    int group = (ushort)Marshal.ReadInt16(buf, off + 12);
                    int lp = Marshal.ReadByte(buf, off + 14);
                    int core = Marshal.ReadByte(buf, off + 15);
                    int eff = Marshal.ReadByte(buf, off + 18);
                    list.Add(new LogicalCpu(group, lp, core, eff));
                }
                off += size;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list.OrderBy(c => c.Group).ThenBy(c => c.Index).ToList();
    }

    public static ulong Mask(IEnumerable<LogicalCpu> cpus) => cpus.Where(c => c.Group == 0).Aggregate(0UL, (m, c) => m | (1UL << c.Index));
}
