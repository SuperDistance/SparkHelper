using SparkHelper.Core.Native;
using SparkHelper.Core.Sensors;

namespace SparkHelper.Core.Diagnostics;

public enum StressTarget { All, PCores, ECores }

/// <summary>Native ARM64 busy-loop load, pinned per logical CPU, for power measurements.</summary>
public sealed class CpuStress : IDisposable
{
    volatile bool _run;
    readonly List<Thread> _threads = new();
    static double _sink;
    long _blocks;

    /// <summary>Work done so far, in blocks of 200k sqrt+sin iterations (a throughput measure).</summary>
    public long Blocks => Interlocked.Read(ref _blocks);
    public void ResetCount() => Interlocked.Exchange(ref _blocks, 0);

    public static IReadOnlyList<LogicalCpu> CpusFor(StressTarget t) => t switch
    {
        StressTarget.PCores => CpuTopology.PerformanceCores.ToList(),
        StressTarget.ECores => CpuTopology.EfficiencyCores.ToList(),
        _ => CpuTopology.Cpus,
    };

    public void Start(StressTarget target)
    {
        Stop();
        _run = true;
        foreach (var cpu in CpusFor(target))
        {
            int idx = cpu.Index;
            var t = new Thread(() =>
            {
                Win32.SetThreadAffinityMask(Win32.GetCurrentThread(), (UIntPtr)(1UL << idx));
                double x = 1.0;
                while (_run)
                {
                    for (int k = 0; k < 200_000; k++) { x = Math.Sqrt(x * 1.0000001 + k); x = Math.Sin(x) + 1.5; }
                    Volatile.Write(ref _sink, x);
                    Interlocked.Increment(ref _blocks);
                }
            }) { IsBackground = true, Name = $"stress-{idx}" };
            t.Start();
            _threads.Add(t);
        }
    }

    public void Stop()
    {
        _run = false;
        foreach (var t in _threads) t.Join(2000);
        _threads.Clear();
    }

    public void Dispose() => Stop();
}
