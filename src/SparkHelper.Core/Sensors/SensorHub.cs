using SparkHelper.Core.Native;

namespace SparkHelper.Core.Sensors;

public sealed record CpuReading(double? UtilPct, double? FreqMHz, double? PerfPct, double? PCoreUtilPct, double? ECoreUtilPct)
{
    public CpuPowerReading? Power { get; init; }
}

public sealed record BatteryReading(bool AcOnline, bool Charging, bool Discharging, double RateW, double RemainingWh, double MaxWh)
{
    public double Percent => MaxWh > 0 ? RemainingWh / MaxWh * 100 : 0;
    /// <summary>Whole-system draw. Only meaningful on battery, where it is measured by the fuel gauge.</summary>
    public double? SystemDrawW => Discharging ? -RateW : null;
}

public sealed record SensorSnapshot(
    DateTime Time, CpuReading Cpu, IReadOnlyList<GpuReading> Gpus, BatteryReading? Battery,
    double? PowerMeterW, IReadOnlyDictionary<string, double> ThermalZonesC)
{
    public GpuReading? Gpu => Gpus.FirstOrDefault(g => !g.IsNpu);
    public GpuReading? Npu => Gpus.FirstOrDefault(g => g.IsNpu);
    public double? MaxThermalC => ThermalZonesC.Count == 0 ? null : ThermalZonesC.Values.Max();
}

/// <summary>
/// One place that samples every sensor we can reach without admin rights or a kernel driver.
/// Call <see cref="Sample"/> about once a second (the battery fuel gauge and PDH rates update at ~1 Hz).
/// </summary>
public sealed class SensorHub : IDisposable
{
    const string CpuUtil = @"\Processor Information(_Total)\% Processor Utility";
    const string CpuFreq = @"\Processor Information(_Total)\Processor Frequency";
    const string CpuPerf = @"\Processor Information(_Total)\% Processor Performance";
    const string PowerMeter = @"\Power Meter(_Total)\Power";

    readonly PdhQuery _pdh = new();
    readonly FrameViewCpuPower _frameView;
    NvidiaAppCpuPower? _nvidiaCpuPower;     // fallback, created only when FrameView cannot report
    readonly List<(string Path, LogicalCpu Cpu)> _cores = new();
    readonly List<(string Path, string Name, bool Tenths)> _zones = new();
    bool _hasCpuRail;

    /// <param name="cpuPower">Start reading CPU watts right away (see <see cref="CpuPowerWanted"/>).</param>
    public SensorHub(bool cpuPower = true)
    {
        _cpuPowerWanted = cpuPower;
        _frameView = new FrameViewCpuPower(cpuPower);
        _pdh.Add(CpuUtil); _pdh.Add(CpuFreq); _pdh.Add(CpuPerf); _pdh.Add(PowerMeter);
        _pdh.Add(CpuPowerMeter.Counter);
        foreach (var cpu in CpuTopology.Cpus)
        {
            string p = $@"\Processor Information({cpu.Group},{cpu.Index})\% Processor Utility";
            if (_pdh.Add(p)) _cores.Add((p, cpu));
        }
        AddThermalCounters(_pdh, _zones);
        _pdh.Collect();   // rate counters need a first sample
    }

    public SensorSnapshot Sample()
    {
        _pdh.Collect();
        double? pUtil = null, eUtil = null;
        if (CpuTopology.IsHybrid && _cores.Count > 0)
        {
            int max = _cores.Max(c => c.Cpu.EfficiencyClass);
            pUtil = Avg(_cores.Where(c => c.Cpu.EfficiencyClass == max).Select(c => _pdh.Get(c.Path)));
            eUtil = Avg(_cores.Where(c => c.Cpu.EfficiencyClass != max).Select(c => _pdh.Get(c.Path)));
        }
        var rail = CpuPowerMeter.Read(_pdh.GetInstances(CpuPowerMeter.Counter));
        if (rail is not null && !_hasCpuRail) { _hasCpuRail = true; UpdateCpuPowerSources(); }
        var cpu = new CpuReading(_pdh.Get(CpuUtil), _pdh.Get(CpuFreq), _pdh.Get(CpuPerf), pUtil, eUtil)
        {
            Power = rail ?? _frameView.Reading ?? NvidiaFallback()?.Reading,
        };

        double? meter = _pdh.Get(PowerMeter) is double mw && mw > 0 ? mw / 1000.0 : null;
        return new SensorSnapshot(DateTime.Now, cpu, Nvml.Read(), ReadBattery(), meter, ReadZones(_pdh, _zones));
    }

    static void AddThermalCounters(PdhQuery query, List<(string Path, string Name, bool Tenths)> zones)
    {
        // High Precision Temperature is in tenths of a Kelvin; fall back to whole Kelvin.
        var hp = PdhQuery.Expand(@"\Thermal Zone Information(*)\High Precision Temperature");
        if (hp.Count > 0) foreach (var p in hp) { if (query.AddLocalized(p)) zones.Add((p, PdhQuery.InstanceOf(p), true)); }
        else foreach (var p in PdhQuery.Expand(@"\Thermal Zone Information(*)\Temperature")) { if (query.AddLocalized(p)) zones.Add((p, PdhQuery.InstanceOf(p), false)); }
    }

    static Dictionary<string, double> ReadZones(PdhQuery query, List<(string Path, string Name, bool Tenths)> counters)
    {
        var zones = new Dictionary<string, double>();
        foreach (var z in counters)
        {
            if (query.Get(z.Path) is double k && k > 0)
                zones[z.Name] = Math.Round((z.Tenths ? k / 10.0 : k) - 273.15, 1);
        }
        return zones;
    }

    internal static IReadOnlyDictionary<string, double> ReadThermalZones()
    {
        using var query = new PdhQuery();
        var counters = new List<(string Path, string Name, bool Tenths)>();
        AddThermalCounters(query, counters);
        query.Collect();
        return ReadZones(query, counters);
    }

    static double? Avg(IEnumerable<double?> values)
    {
        var v = values.Where(x => x.HasValue).Select(x => x!.Value).ToList();
        return v.Count == 0 ? null : v.Average();
    }

    public static BatteryReading? ReadBattery()
    {
        uint st = Win32.CallNtPowerInformation(Win32.SystemBatteryStateLevel, IntPtr.Zero, 0, out var b,
            (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32.SystemBatteryState>());
        if (st != 0 || b.BatteryPresent == 0) return null;
        return new BatteryReading(b.AcOnLine != 0, b.Charging != 0, b.Discharging != 0,
            b.Rate / 1000.0, b.RemainingCapacity / 1000.0, b.MaxCapacity / 1000.0);
    }

    bool _cpuPowerWanted;

    /// <summary>
    /// Whether CPU watts are needed. The FrameView session (and the NVIDIA helper processes it starts) and the NVIDIA app
    /// fallback only run while this is true; a Windows energy-meter rail is read regardless.
    /// </summary>
    public bool CpuPowerWanted
    {
        get => _cpuPowerWanted;
        set { if (_cpuPowerWanted == value) return; _cpuPowerWanted = value; UpdateCpuPowerSources(); }
    }

    void UpdateCpuPowerSources()
    {
        _frameView.Active = _cpuPowerWanted && !_hasCpuRail;
        if (!_frameView.Active && _nvidiaCpuPower is not null) { _nvidiaCpuPower.Dispose(); _nvidiaCpuPower = null; }
    }

    NvidiaAppCpuPower? NvidiaFallback()
    {
        if (_frameView.Broken && _frameView.Active) _nvidiaCpuPower ??= new NvidiaAppCpuPower();
        return _nvidiaCpuPower;
    }

    public async Task WaitForCpuPowerAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        await _frameView.WaitAsync(timeout).ConfigureAwait(false);
        if (_frameView.Reading is null && NvidiaFallback() is { } app)
            await app.WaitAsync(deadline - DateTime.UtcNow is { Ticks: > 0 } left ? left : TimeSpan.Zero).ConfigureAwait(false);
    }

    /// <summary>Why CPU watts are unavailable (or which source reports them).</summary>
    public string CpuPowerStatus => !_cpuPowerWanted ? "CPU power reading paused"
        : _nvidiaCpuPower is { } app ? $"{_frameView.Status}; {app.Status}" : _frameView.Status;

    public void Dispose()
    {
        _frameView.Dispose();
        _nvidiaCpuPower?.Dispose();
        _pdh.Dispose();
    }
}
