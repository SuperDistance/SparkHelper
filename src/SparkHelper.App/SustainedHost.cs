using SparkHelper.Core.Config;
using SparkHelper.Core.Sensors;
using SparkHelper.Core.Sustained;

namespace SparkHelper.App;

/// <summary>
/// Runs the sustained-performance controller inside the tray app: fed from the app's own sensor sampling (no extra
/// polling), records telemetry while the GPU is busy (or the controller is active) and every controller event.
/// </summary>
internal sealed class SustainedHost : IDisposable
{
    public SustainedController Controller { get; }
    public PlatformIdentity Identity { get; private set; }
    public SustainedSupport Support { get; private set; }
    public Compatibility Compat => Support.Compatibility;
    public NvpcfHealth Nvpcf { get; private set; }
    public event Action<ControllerEvent>? EventRaised;

    SustainedRecorder? _rec;
    string _recDay = "";
    DateTime _lastSample = DateTime.MinValue, _cfgRead = DateTime.MinValue, _platformRead, _batteryAsked = DateTime.MinValue, _stateRead = DateTime.MinValue, _chargeRead = DateTime.MinValue;
    Core.Platform.BatteryFlow _flow = new(null, null, null);
    BatteryTempState? _battery;

    /// <summary>Readings older than this are not used (the helper reads the battery on each of its runs).</summary>
    public static readonly TimeSpan BatteryMaxAge = TimeSpan.FromMinutes(5);
    /// <summary>While the GPU is busy and the feature is active, ask the helper for a fresh battery reading this often.</summary>
    public static readonly TimeSpan BatteryRefresh = TimeSpan.FromMinutes(2);
    AppConfig _cfg = AppConfig.Load();

    public SustainedHost()
    {
        Identity = PlatformIdentity.Read();
        Support = SustainedProviderRegistry.BuiltIn.Resolve(Identity);
        Nvpcf = NvpcfHealth.Read();
        _platformRead = DateTime.Now;
        Controller = new SustainedController(new HelperReasserter(), () => Cfg.Sustained, () => Support,
            () => Cfg.Suspended ? 0 : Cfg.Find(Cfg.CurrentMode)?.GpuMaxClockMHz,
            () => Cfg.Suspended ? null : Cfg.Find(Cfg.CurrentMode)?.ThermalPreset);
        Controller.EventRaised += e => { try { Recorder().Write(e); } catch { } EventRaised?.Invoke(e); };
    }

    /// <summary>Config re-read at most every 5 s (CLI changes such as `spark sustained stop` are picked up quickly).</summary>
    public AppConfig Cfg
    {
        get
        {
            if (DateTime.Now - _cfgRead > TimeSpan.FromSeconds(5)) { _cfg = AppConfig.Load(); _cfgRead = DateTime.Now; }
            return _cfg;
        }
    }

    public void InvalidateConfig() => _cfgRead = DateTime.MinValue;

    /// <summary>Called from the app's sensor tick; samples at the configured interval.</summary>
    public void Observe(SensorSnapshot snap)
    {
        var s = Cfg.Sustained.Normalized();
        if (snap.Time - _lastSample < TimeSpan.FromSeconds(s.SampleSec) - TimeSpan.FromMilliseconds(300)) return;
        _lastSample = snap.Time;
        if (DateTime.Now - _platformRead > TimeSpan.FromMinutes(10)) RefreshPlatform();
        var sample = SustainedSample.From(snap, Support.Provider) with { GpuCoreMv = Core.Tuning.UndervoltProbe.ReadCoreMv() };
        if (DateTime.Now - _stateRead > TimeSpan.FromSeconds(10)) { _battery = HelperState.Load().Battery; _stateRead = DateTime.Now; }
        if (DateTime.Now - _chargeRead > TimeSpan.FromSeconds(10)) { _flow = Core.Platform.BatteryCharge.Read(); _chargeRead = DateTime.Now; }
        sample = sample with { BatteryChargeW = sample.OnAc == true ? _flow.ChargeW : 0, BatteryDischargeW = _flow.DischargeW, BatteryMwh = _flow.RemainingMwh };
        if (_battery is { TempC: double bt } b && DateTime.Now - b.At <= BatteryMaxAge)
            sample = sample with { BatteryTempC = bt, BatteryTempAt = b.At };
        RefreshBattery(sample, s);
        Controller.Observe(sample);
        bool record = sample.GpuUtil >= 30 || s.Mode == SustainedMode.Experimental || Controller.State == ControllerState.Recovering;
        if (record) { try { Recorder().Write(sample, Controller.LastClassification?.Kind, Controller.State); } catch { } }
    }

    /// <summary>
    /// Battery temperature is readable only elevated (HP WMI 0x07), so the tuning helper takes it on each run. Under
    /// sustained GPU load with the feature active, start a helper run when the reading is older than 2 minutes (the run
    /// re-applies the current profile, which changes nothing when it is already active).
    /// </summary>
    void RefreshBattery(SustainedSample sample, SustainedSettings s)
    {
        if (s.Mode == SustainedMode.MonitorOnly || !sample.Busy || !Compat.ControlAllowed) return;
        if (_battery is { } b && DateTime.Now - b.At < BatteryRefresh) return;
        if (DateTime.Now - _batteryAsked < BatteryRefresh || Controller.State == ControllerState.Recovering) return;
        _batteryAsked = DateTime.Now;
        _ = Task.Run(() => { try { Core.Service.TuningHelper.TriggerApply(); } catch { } });
    }

    public void RefreshPlatform()
    {
        Identity = PlatformIdentity.Read();
        Support = SustainedProviderRegistry.BuiltIn.Resolve(Identity);
        Nvpcf = NvpcfHealth.Read();
        _platformRead = DateTime.Now;
    }

    public void OnResume() { RefreshPlatform(); Controller.OnResume(DateTime.Now); }

    SustainedRecorder Recorder()
    {
        string day = DateTime.Now.ToString("yyyyMMdd");
        if (_rec is null || day != _recDay)
        {
            _rec?.Dispose();
            _rec = new SustainedRecorder(stem: day);
            _recDay = day;
            // Once a day: drop telemetry older than the retention setting.
            try { SustainedRecorder.Prune(SustainedRecorder.Folder, Cfg.Sustained.Normalized().KeepLogDays, DateTime.Now); } catch { }
        }
        return _rec;
    }

    public string ExportDiagnostics() =>
        SustainedDiagnostics.Export(SustainedDiagnostics.Build(Identity, Nvpcf, Cfg, Controller.History, Controller, HelperState.Load()));

    public void Dispose() => _rec?.Dispose();
}
