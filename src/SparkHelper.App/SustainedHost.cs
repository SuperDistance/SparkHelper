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
    public Compatibility Compat { get; private set; }
    public NvpcfHealth Nvpcf { get; private set; }
    public event Action<ControllerEvent>? EventRaised;

    SustainedRecorder? _rec;
    string _recDay = "";
    DateTime _lastSample = DateTime.MinValue, _cfgRead = DateTime.MinValue, _platformRead;
    AppConfig _cfg = AppConfig.Load();

    public SustainedHost()
    {
        Identity = PlatformIdentity.Read();
        Compat = HpN1xCompatibility.Evaluate(Identity);
        Nvpcf = NvpcfHealth.Read();
        _platformRead = DateTime.Now;
        Controller = new SustainedController(new HelperReasserter(), () => Cfg.Sustained, () => Compat,
            () => Cfg.Suspended ? 0 : Cfg.Find(Cfg.CurrentMode)?.GpuMaxClockMHz,
            () => Cfg.Suspended ? null : Cfg.Find(Cfg.CurrentMode)?.FanMode);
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
        var sample = SustainedSample.From(snap);
        Controller.Observe(sample);
        bool record = sample.GpuUtil >= 30 || s.Mode == SustainedMode.Experimental || Controller.State == ControllerState.Recovering;
        if (record) { try { Recorder().Write(sample, Controller.LastClassification?.Kind, Controller.State); } catch { } }
    }

    public void RefreshPlatform()
    {
        Identity = PlatformIdentity.Read();
        Compat = HpN1xCompatibility.Evaluate(Identity);
        Nvpcf = NvpcfHealth.Read();
        _platformRead = DateTime.Now;
    }

    public void OnResume() { RefreshPlatform(); Controller.OnResume(DateTime.Now); }

    SustainedRecorder Recorder()
    {
        string day = DateTime.Now.ToString("yyyyMMdd");
        if (_rec is null || day != _recDay) { _rec?.Dispose(); _rec = new SustainedRecorder(stem: day); _recDay = day; }
        return _rec;
    }

    public string ExportDiagnostics() =>
        SustainedDiagnostics.Export(SustainedDiagnostics.Build(Identity, Nvpcf, Cfg, Controller.History, Controller, HelperState.Load()));

    public void Dispose() => _rec?.Dispose();
}
