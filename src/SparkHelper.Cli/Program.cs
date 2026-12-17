using System.Globalization;
using System.Reflection;
using SparkHelper.Cli;
using SparkHelper.Core.Config;
using SparkHelper.Core.Diagnostics;
using SparkHelper.Core.Fan;
using SparkHelper.Core;
using SparkHelper.Core.Tuning;
using SparkHelper.Core.Service;
using SparkHelper.Core.Memory;
using SparkHelper.Core.NvApp;
using SparkHelper.Core.Platform;
using SparkHelper.Core.Power;
using SparkHelper.Core.Sensors;
using SparkHelper.Core.Update;

// Before any P/Invoke: native libraries come from System32 only (the tuning helper runs elevated).
SparkHelper.Core.Native.SystemLibraries.Protect(typeof(Program).Assembly);
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
var a = args.Select(x => x.Trim()).ToList();
string cmd = a.Count > 0 ? a[0].ToLowerInvariant() : "status";
if (cmd == "profile") cmd = "mode";   // the app calls them profiles; "mode" stays for existing scripts
if (a.Contains("-h", StringComparer.OrdinalIgnoreCase) || a.Contains("--help", StringComparer.OrdinalIgnoreCase))
{
    if (cmd == "settings") return await SettingsCommand.RunAsync(["schema"]);
    // "spark fan --help" shows the fan commands, not all ninety lines.
    if (cmd.StartsWith('-') || !HelpFor(cmd)) Help();
    return 0;
}
if (a.Contains("--version", StringComparer.OrdinalIgnoreCase))
{
    Console.WriteLine(typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion);
    return 0;
}
if (cmd == "settings") return await SettingsCommand.RunAsync(args.Skip(1).ToArray());
if (cmd == "sustained") return await SustainedCommand.RunAsync(args.Skip(1).ToArray());
if (cmd == "undervolt") return UndervoltCommand.Run(args.Skip(1).ToArray());
if (cmd == "efficiency") return EfficiencyCommand.Run(args.Skip(1).ToArray());
string? Opt(string name) { int i = a.IndexOf(name); return i >= 0 && i + 1 < a.Count ? a[i + 1] : null; }
bool Flag(string name) => a.Contains(name);

try
{
    switch (cmd)
    {
        case "status": await Status(); break;
        case "monitor": await Monitor(); break;
        case "mode": await Mode(); break;
        case "cpu": Cpu(); break;
        case "lid": Lid(); break;
        case "battery-boost": await BatteryBoost(); break;
        case "memory": MemoryCmd(); break;
        case "probe": await Probe(); break;
        case "fan": return await Fan();
        case "stress": await Stress(); break;
        case "load": return await Load();
        case "powertest": await RunPowerTest(); break;
        case "perftest": await RunPerfTest(); break;
        case "draintest": await RunDrainTest(); break;
        case "events": Events(); break;
        case "tune": Tune(); break;
        case "service": Service(); break;
        case "auto": await Auto(); break;
        case "apply-tuning": Console.WriteLine(TuningHelper.ApplyFromConfig()); break;
        case "gpu-clock": GpuClock(); break;
        case "restore": foreach (var l in ModeManager.RestoreWindowsDefaults(AppConfig.Load())) Console.WriteLine(l); break;
        case "selftest": return SelfTest();
        case "update": return await Update();
        case "help":
            if (a.Count < 2) { Help(); break; }
            string topic = a[1].ToLowerInvariant() == "profile" ? "mode" : a[1].ToLowerInvariant();
            if (HelpFor(topic)) break;
            Console.Error.WriteLine(UnknownCommand(topic));
            return 2;
        // The whole help used to follow, pushing the message off the screen.
        default: Console.Error.WriteLine(UnknownCommand(cmd)); return 2;
    }
    return 0;
}
catch (UsageException e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}
catch (Exception e)
{
    Console.Error.WriteLine($"error: {e.Message}");
    return 1;
}

static string UnknownCommand(string name)
{
    // Every command in 'spark help'. "apply-tuning" is left out on purpose: the scheduled task runs it, people do not.
    string[] commands = ["status", "monitor", "mode", "profile", "cpu", "lid", "battery-boost", "memory", "probe", "fan", "stress", "load", "powertest", "perftest",
        "draintest", "events", "tune", "service", "auto", "gpu-clock", "restore", "selftest", "help", "settings", "sustained", "undervolt", "efficiency", "update"];
    string hint = CliText.Suggest(name, commands) is string near ? $" Did you mean 'spark {near}'?" : "";
    return $"Unknown command '{name}'.{hint} Run 'spark help' for the list of commands.";
}

/// <summary>Compares this build with the latest GitHub release. It only reports: the tray app installs updates.</summary>
async Task<int> Update()
{
    using var client = new UpdateClient();
    var check = await client.CheckAsync(UpdateClient.InstalledVersion);
    if (Flag("--json"))
    {
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            installed = check.Installed?.ToString(),
            latest = check.Latest?.Version.ToString(),
            state = check.State switch { UpdateState.Available => "available", UpdateState.UpToDate => "upToDate", _ => "unknown" },
            page = check.Latest?.PageUrl,
            published = check.Latest?.Published,
            problem = check.Problem,
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        return check.State == UpdateState.Unknown ? 1 : 0;
    }
    Console.WriteLine($"Installed  {check.Installed?.ToString() ?? "(unknown build)"}");
    if (check.Latest is not { } latest)
    {
        Console.Error.WriteLine($"Latest     unknown: {check.Problem}");
        Console.Error.WriteLine($"Releases   {UpdateClient.ReleasesUrl}");
        return 1;
    }
    Console.WriteLine($"Latest     {latest.Version}{(latest.Published is { } at ? $"  (released {at.LocalDateTime:yyyy-MM-dd})" : "")}");
    Console.WriteLine($"Page       {latest.PageUrl}");
    Console.WriteLine(check.State == UpdateState.Available
        ? $"An update is available. In the tray menu choose \"Update to {latest.Version}…\", or download the ZIP from the page above."
        : "This is the latest release.");
    return 0;
}

/// <summary>Prints the help lines of one command. False when the help has none for it.</summary>
static bool HelpFor(string command)
{
    var lines = CliText.Section(HelpText(), command);
    if (lines.Count == 0) return false;
    foreach (string line in lines) Console.WriteLine(line);
    return true;
}

static void Help() => Console.WriteLine(HelpText());

static string HelpText() => ("""
SparkHelper CLI (RTX Spark / Windows on ARM)

  spark --version                      show the build version for a device or bug report
  spark help [command]                 this list, or only one command's lines (also: spark <command> --help)
  spark selftest                       run built-in checks without touching hardware
  spark update [--json]                compare this build with the latest release on GitHub (installs nothing)
  spark status                         one-shot sensors, power settings and memory split
  spark settings schema|get            JSON settings contract or saved profiles and live Windows values
  spark settings set [--profile NAME]  save a JSON settings patch from stdin
  spark settings apply NAME            apply a saved profile and report outcomes as JSON
  spark settings new NAME [--from PROFILE]
                                       copy a profile (the current one by default) under a new name
  spark settings delete NAME           delete a custom profile; built-ins and the profile in effect stay
  spark monitor [--interval ms] [--csv file] [--duration s]
  spark mode [performance|efficient|"battery saver"|<custom>]   list profiles or apply one (alias: spark profile)
  spark cpu [--max N] [--dc N] [--boost <mode>] [--freq-max MHz] [--freq-max-dc MHz] [--epp 0-100] [--epp-dc 0-100]
            CPU max state %, boost, frequency cap (0 = none), energy/performance preference (0 = perf)
            boost modes: Disabled Enabled Aggressive EfficientEnabled EfficientAggressive
  spark lid [nothing|sleep|hibernate|shutdown] [--ac-only]
  spark battery-boost [on|off]         NVIDIA Battery Boost (via the NVIDIA app MCP server)
  spark memory                         unified memory split + what-if table
  spark memory plan --preset gaming | --llm 70 --bits 4 --ctx 32 | --gpu-gb 40 [--os-gb N]
                                       recommend a GPU/RAM split for a workload
  spark probe                          which hardware interfaces this machine exposes
  spark fan [status]                   Windows cooling policy and firmware thermal preset readback
  spark fan preset                     list supported firmware thermal presets
  spark fan preset [<provider-id>:]<preset-id>
                                       save and apply a firmware thermal preset to the current profile
  spark fan mode performance|balanced|cool|quiet|adaptive
                                       legacy aliases for the HP firmware thermal presets
  spark fan experimental [on|off]      firmware presets on a laptop model they were not validated on (off by default)
  spark fan policy ac|battery active|passive|default
                                       set cooling policy for the current SparkHelper profile
  spark fan trace [--seconds N | --etl file] [--csv file]
                                       capture ACPI fan RPM events (elevated) or read an existing trace
  spark load [cpu|gpu|gpumem|both|idle] [--seconds N] [--cool-to C]
                                       full load on all CPU cores, the GPU, or both (default both, 60 s), with power,
                                       clocks, temperature and throughput every 5 s and averages at the end;
                                       gpumem makes the GPU copy 2 GB of buffers instead of computing: a load limited
                                       by memory traffic, like text generation with a local model;
                                       idle takes the same readings without a load, --cool-to waits (up to 3 min)
                                       until the SoC is at or below C before it starts
  spark stress [--target all|p|e] [--seconds N]
  spark powertest [--seconds N]        on battery: idle / E / P / all-core system watts
  spark tune                           what can be tuned on this GPU/driver/CPU (NVML + NVAPI + CPPC)
  spark auto [on|off] [--ac <profile>] [--battery <profile>]
                                       switch profile automatically on AC / battery (picking a profile
                                       manually also sets it for the current power source)
  spark service install|uninstall|status
                                       tuning helper: applies GPU caps and thermal presets at logon/resume and on
                                       profile switch without UAC (one-time UAC to install)
  spark gpu-clock --max MHz [--min MHz] | --reset
                                       lock GPU clock range (power/undervolt-like cap; UAC; until reboot)
  spark perftest [--profiles performance,efficient] [--seconds N] [--no-gpu] [--csv file]
                                       measure the current settings by default, or compare named profiles
                                       CPU-only, GPU-only (WSL PyTorch), and combined throughput
  spark draintest [--seconds 60] [--profiles "battery saver,efficient,performance"]
                                       on battery: idle drain and estimated runtime per profile
  spark events [--hours 24]            display-driver stalls (live kernel dumps) and what preceded them
  spark restore                        restore the Windows settings captured on first run
""" + Environment.NewLine + SustainedCommand.Help + Environment.NewLine + UndervoltCommand.Help + Environment.NewLine + EfficiencyCommand.Help);

/// <summary>Clears the "Sampling…" note written while a command waits for its first sensor readings.</summary>
static void ClearProgress(bool shown) { if (shown) Console.Error.Write("\r" + new string(' ', 40) + "\r"); }

/// <summary>On a console, says that sensors are being sampled (the first CPU power reading takes up to 6 s). Nothing when output is redirected.</summary>
static bool ShowProgress()
{
    if (Console.IsOutputRedirected || Console.IsErrorRedirected) return false;
    Console.Error.Write("Sampling sensors…");
    return true;
}

static string F(double? v, string fmt = "0.0") => v is double d ? d.ToString(fmt) : "-";

static async Task Status()
{
    using var hub = new SensorHub();
    bool progress = ShowProgress();
    await Task.WhenAll(Task.Delay(1000), hub.WaitForCpuPowerAsync(TimeSpan.FromSeconds(6)));
    var s = hub.Sample();
    ClearProgress(progress);
    var c = s.Cpu;
    // Which SparkHelper profile is in effect comes first: the lines below are what Windows and the hardware report.
    var saved = AppConfig.Load();
    Console.WriteLine($"Profile  {(saved.Suspended ? "none (Windows defaults restored; select a profile to resume)" : saved.CurrentMode)}" +
        $"  auto-switch {(saved.AutoSwitch ? $"on (AC {saved.AcProfile}, battery {saved.BatteryProfile})" : "off")}");
    Console.WriteLine($"CPU      util {F(c.UtilPct, "0")}%  (P {F(c.PCoreUtilPct, "0")}% / E {F(c.ECoreUtilPct, "0")}%)  freq {F(c.FreqMHz, "0")} MHz  perf {F(c.PerfPct, "0")}%");
    Console.WriteLine(c.Power is { } cpuPower
        ? $"CPU W    {cpuPower.Watts:0.###} W ({cpuPower.Scope}, {cpuPower.Source})" +
          (cpuPower.PCoreWatts is double pw && cpuPower.ECoreWatts is double ew ? $"  P {pw:0.###} W / E {ew:0.###} W" : "")
        : $"CPU W    unavailable (no readable Windows CPU rail; {hub.CpuPowerStatus})");
    foreach (var g in s.Gpus)
        Console.WriteLine($"{(g.IsNpu ? "NPU" : "GPU"),-8} {F(g.PowerW, "0.00")} W  {g.TempC?.ToString() ?? "-"} C  {g.ClockMHz?.ToString() ?? "-"}/{g.MaxClockMHz?.ToString() ?? "-"} MHz  util {g.UtilPct?.ToString() ?? "-"}%  P{g.PState?.ToString() ?? "-"}  limits: {g.ReasonsText}");
    var statusCfg = AppConfig.Load();
    var statusMode = statusCfg.Suspended ? null : statusCfg.Find(statusCfg.CurrentMode);
    if (s.Gpu is { } sg && GpuClampCheck.LooksClamped(sg, statusMode))
        Console.WriteLine("Warning  " + GpuClampCheck.Explain(sg, statusMode));
    else if (statusMode is not null && ThermalPresetRegistry.BuiltIn.Resolve(statusMode.ThermalPreset) is
             { Provider: { } provider, Preset: { Warning: string warning } preset })
    {
        string setting = provider.Id == HpThermalPresets.ProviderId ? $"fan mode {statusMode.FanMode}" : $"thermal preset {preset.Label}";
        Console.WriteLine($"Note     the {statusMode.Name} profile uses {setting}: {warning}");
    }
    if (s.Battery is { } b)
        Console.WriteLine($"Battery  {b.Percent:0}%  {(b.AcOnline ? "AC" : "battery")}  rate {b.RateW:+0.0;-0.0} W{(b.SystemDrawW is double w ? $"  (system draw {w:0.0} W)" : "")}");
    if (BatteryInfo.Read() is { } bh)
        Console.WriteLine($"Health   {bh.HealthPct:0}% ({bh.FullChargeWh:0.0} of {bh.DesignWh:0.0} Wh design), {bh.Cycles} cycles, {bh.Chemistry}");
    Console.WriteLine($"Display  {DisplayRefresh.CurrentHz} Hz (available {string.Join("/", DisplayRefresh.AvailableHz())})");
    if (s.ThermalZonesC.Count > 0) Console.WriteLine($"Thermal  max {F(s.MaxThermalC)} C  [{string.Join(", ", s.ThermalZonesC.Select(z => $"{z.Key}={z.Value:0}"))}]");
    Console.WriteLine($"Cooling  Windows policy AC {PowerControl.GetCooling(true)} / battery {PowerControl.GetCooling(false)}");
    Console.WriteLine($"Power    mode {PowerControl.GetOverlay()}{(PowerControl.EnergySaverOn ? " (Energy Saver ON)" : "")}  CPU max AC {PowerControl.GetCpuMax(true)}% / DC {PowerControl.GetCpuMax(false)}%  boost {PowerControl.GetBoost(true)}/{PowerControl.GetBoost(false)}  lid {PowerControl.GetLid(true)}/{PowerControl.GetLid(false)}");
    PrintMemory(UnifiedMemory.Read(), false);
}

static void PrintMemory(MemoryReport m, bool table)
{
    Console.WriteLine($"Memory   installed {m.InstalledGB:0} GB | GPU dedicated {F(m.CarveoutGB)} GB (used {F(m.CarveoutUsedGB)}) | OS RAM {m.OsVisibleGB:0.0} GB (free {m.OsAvailableGB:0.0}) | GPU may borrow {F(m.SharedGpuGB)} GB | CPU-only {F(m.CpuOnlyGB)} GB");
    if (!m.Unified)
    {
        // The firmware range and the what-if table describe an RTX Spark carve-out; a discrete GPU has neither.
        Console.WriteLine("Not a unified-memory GPU: the dedicated memory is separate video memory, so there is no RAM split to plan.");
        return;
    }
    var view = AllocationStore.Get(AppConfig.Load(), m);
    var fw = view.Info;
    Console.WriteLine($"Firmware active {fw.ActiveMiB} MiB, requested {fw.CurrentMiB} MiB{(fw.RestartPending ? "  ** RESTART PENDING **" : "")} | range {fw.MinMiB}-{fw.MaxMiB} MiB step {fw.StepMiB} | default {fw.DefaultMiB}" +
        (view.Source == AllocationSource.Estimated ? "" : $" | Intelligent Carveout {(fw.IntelligentCarveoutSupported ? (fw.IntelligentCarveoutActive ? "on" : "off") : "n/a")}") + $"  [{view.SourceText}]");
    if (!table) return;
    Console.WriteLine($"DXGI     local budget {F(m.LocalBudgetGB)} GB (usage {F(m.LocalUsageGB, "0.00")}) | non-local budget {F(m.NonLocalBudgetGB)} GB (usage {F(m.NonLocalUsageGB, "0.00")})");
    Console.WriteLine();
    Console.WriteLine("What-if (NVIDIA rule: shared = clamp(post-carveout - 16 GB, 50%..80%)):");
    Console.WriteLine("  GPU dedicated (MiB)   | OS RAM | GPU can borrow | CPU-only | GPU total");
    Console.WriteLine($"  (firmware-reserved {m.FirmwareReservedGB:0.0} GB assumed constant; {fw.StepMiB} MiB steps, round values shown)");
    foreach (var p in UnifiedMemory.ProjectOptions(m, fw))
    {
        int mib = (int)Math.Round(p.CarveoutGB * 1024);
        string tag = fw is null ? "" : mib == fw.ActiveMiB ? "  <- active" : mib == fw.CurrentMiB ? "  <- requested" : mib == fw.DefaultMiB ? "  (default)" : "";
        Console.WriteLine($"  {p.CarveoutGB,5:0.#} GB ({mib,6})  | {p.OsVisibleGB,5:0} GB | {p.SharedGB,9:0.0} GB   | {p.CpuOnlyGB,5:0.0} GB | {p.GpuTotalGB,5:0.0} GB{tag}");
    }
    Console.WriteLine();
    Console.WriteLine("Change it in NVIDIA app > System > Advanced > GPU Memory Allocation (applies after restart).");
}

void MemoryCmd()
{
    if (a.Count >= 2 && a[1] == "plan") { MemoryPlanCmd(); return; }
    PrintMemory(UnifiedMemory.Read(), true);
    if (Flag("--open")) Console.WriteLine(UnifiedMemory.OpenNvidiaApp() ? "Opened NVIDIA app." : "NVIDIA app not found.");
}

async Task Monitor()
{
    int interval = int.TryParse(Opt("--interval"), out var iv) ? Math.Max(250, iv) : 1000;
    int duration = int.TryParse(Opt("--duration"), out var du) ? du : 0;
    string? csv = Opt("--csv");
    using var hub = new SensorHub();
    StreamWriter? w = null;
    if (csv != null)
    {
        w = new StreamWriter(csv, append: false);
        w.WriteLine("time,cpu_util,p_util,e_util,cpu_mhz,gpu_w,gpu_c,gpu_mhz,gpu_util,npu_w,gpu_reasons,battery_rate_w,system_draw_w,thermal_max_c,power_meter_w,cpu_w,cpu_power_scope,cpu_power_source");
    }
    var end = duration > 0 ? DateTime.Now.AddSeconds(duration) : DateTime.MaxValue;
    Console.WriteLine("time      cpu%  P%   E%   MHz   gpuW   gpuC  gpuMHz gpu%  npuW  sysW   thermC  cpuW  source");
    await Task.Delay(interval);
    while (DateTime.Now < end)
    {
        var s = hub.Sample();
        var g = s.Gpu; var n = s.Npu;
        var cpuPower = s.Cpu.Power;
        Console.WriteLine($"{s.Time:HH:mm:ss}  {F(s.Cpu.UtilPct, "0"),4} {F(s.Cpu.PCoreUtilPct, "0"),4} {F(s.Cpu.ECoreUtilPct, "0"),4} {F(s.Cpu.FreqMHz, "0"),5}  {F(g?.PowerW, "0.00"),5}  {g?.TempC,4}  {g?.ClockMHz,5}  {g?.UtilPct,4}  {F(n?.PowerW, "0.00"),4}  {F(s.Battery?.SystemDrawW),5}  {F(s.MaxThermalC),5}  {F(cpuPower?.Watts),4}  {cpuPower?.Source}");
        w?.WriteLine(string.Join(",", s.Time.ToString("o"), F(s.Cpu.UtilPct), F(s.Cpu.PCoreUtilPct), F(s.Cpu.ECoreUtilPct), F(s.Cpu.FreqMHz, "0"),
            F(g?.PowerW, "0.000"), g?.TempC, g?.ClockMHz, g?.UtilPct, F(n?.PowerW, "0.000"), g?.ReasonsText.Replace(',', '|'),
            F(s.Battery?.RateW, "0.000"), F(s.Battery?.SystemDrawW, "0.000"), F(s.MaxThermalC), F(s.PowerMeterW, "0.000"),
            cpuPower is null ? "" : F(cpuPower.Watts, "0.000"), cpuPower?.Scope, cpuPower?.Source));
        w?.Flush();
        await Task.Delay(interval);
    }
    w?.Dispose();
}

async Task Mode()
{
    var cfg = AppConfig.Load();
    if (a.Count < 2)
    {
        Console.WriteLine($"Current: {cfg.CurrentMode}  (Windows power mode {PowerControl.GetOverlay()})");
        foreach (var m in cfg.Modes)
        {
            Console.WriteLine($"  {m.Name,-14} {m.Description}");
            Console.WriteLine($"  {"",-14} power mode {m.Overlay}, EPP {m.EppAc?.ToString() ?? "-"}/{m.EppDc?.ToString() ?? "-"}, CPU cap {Mhz(m.CpuFreqMaxAc)}/{Mhz(m.CpuFreqMaxDc)}, GPU cap {Mhz(m.GpuMaxClockMHz)}, boost {m.BoostAc?.ToString() ?? "-"}, cooling {m.CoolingAc?.ToString() ?? "-"}/{m.CoolingDc?.ToString() ?? "-"}");
        }
        Console.WriteLine($"Tuning helper: {(TuningHelper.IsInstalled ? "installed" : "not installed (GPU caps need it: spark service install)")}");
        static string Mhz(uint? v) => v is null ? "-" : v == 0 ? "none" : $"{v} MHz";
        Console.WriteLine("Add a profile with spark settings new NAME, then tune it with spark settings set --profile NAME.");
        return;
    }
    var mode = cfg.Find(a[1]) ?? throw new ArgumentException($"No profile named '{a[1]}'. Profiles: {string.Join(", ", cfg.Modes.Select(m => m.Name))}.");
    foreach (var l in await ModeManager.ApplyAsync(cfg, mode)) Console.WriteLine(l);
}

void Cpu()
{
    if (a.Count > 1) AppConfig.Load(); // Capture the original Windows settings before a CLI-first user changes them.
    if (Opt("--max") is string ac) Console.WriteLine($"CPU max AC -> {ac}%: {Code(PowerControl.SetCpuMax(true, uint.Parse(ac)))}");
    if (Opt("--dc") is string dc) Console.WriteLine($"CPU max battery -> {dc}%: {Code(PowerControl.SetCpuMax(false, uint.Parse(dc)))}");
    if (Opt("--boost") is string bs)
    {
        var bm = Enum.Parse<BoostMode>(bs, true);
        Console.WriteLine($"Boost -> {bm}: {Code(PowerControl.SetBoost(true, bm) | PowerControl.SetBoost(false, bm))}");
    }
    if (Opt("--freq-max") is string fa) Console.WriteLine($"CPU freq cap AC -> {fa} MHz: {Code(PowerControl.SetCpuFreqMax(true, uint.Parse(fa)))}");
    if (Opt("--freq-max-dc") is string fd) Console.WriteLine($"CPU freq cap battery -> {fd} MHz: {Code(PowerControl.SetCpuFreqMax(false, uint.Parse(fd)))}");
    if (Opt("--epp") is string ea) Console.WriteLine($"EPP AC -> {ea}: {Code(PowerControl.SetEpp(true, uint.Parse(ea), false) | PowerControl.SetEpp(true, uint.Parse(ea), true))}");
    if (Opt("--epp-dc") is string ed) Console.WriteLine($"EPP battery -> {ed}: {Code(PowerControl.SetEpp(false, uint.Parse(ed), false) | PowerControl.SetEpp(false, uint.Parse(ed), true))}");
    Console.WriteLine($"CPU max AC {PowerControl.GetCpuMax(true)}% (P-class {PowerControl.GetCpuMaxPCores(true)}%) / DC {PowerControl.GetCpuMax(false)}%  boost {PowerControl.GetBoost(true)}/{PowerControl.GetBoost(false)}");
    Console.WriteLine($"Freq cap AC E {PowerControl.GetCpuFreqMax(true)} / P {PowerControl.GetCpuFreqMax(true, true)} MHz, battery E {PowerControl.GetCpuFreqMax(false)} / P {PowerControl.GetCpuFreqMax(false, true)} MHz (0 = none)");
    Console.WriteLine($"EPP AC E {PowerControl.GetEpp(true)} / P {PowerControl.GetEpp(true, true)}, battery E {PowerControl.GetEpp(false)} / P {PowerControl.GetEpp(false, true)} (0 = performance, 100 = efficiency)");
}

void Lid()
{
    if (a.Count >= 2 && !a[1].StartsWith("--"))
    {
        var act = a[1].ToLowerInvariant() switch { "nothing" or "donothing" => LidAction.DoNothing, "sleep" => LidAction.Sleep, "hibernate" => LidAction.Hibernate, "shutdown" => LidAction.ShutDown, _ => throw new ArgumentException("nothing|sleep|hibernate|shutdown") };
        AppConfig.Load();
        Console.WriteLine($"Lid (AC) -> {act}: {Code(PowerControl.SetLid(true, act))}");
        if (!Flag("--ac-only")) Console.WriteLine($"Lid (battery) -> {act}: {Code(PowerControl.SetLid(false, act))}");
    }
    Console.WriteLine($"Lid action: AC {PowerControl.GetLid(true)}, battery {PowerControl.GetLid(false)}");
}

async Task BatteryBoost()
{
    string? state = a.ElementAtOrDefault(1)?.ToLowerInvariant();
    if (a.Count > 2 || state is not (null or "on" or "off")) throw new UsageException("usage: spark battery-boost [on|off]");
    using var nv = new NvAppClient();
    if (!await nv.ConnectAsync()) throw new InvalidOperationException("NVIDIA app MCP server not found. Is the NVIDIA app running?");
    if (state is not null)
    {
        // The NVIDIA app says whether this laptop has the feature; do not send a change it does not offer.
        if ((await nv.GetBatteryBoostAsync())?.Supported != true)
            throw new InvalidOperationException("Battery Boost is not supported on this laptop (reported by the NVIDIA app).");
        Console.WriteLine(await nv.SetBatteryBoostAsync(state == "on"));
    }
    var st = await nv.GetBatteryBoostAsync();
    Console.WriteLine(st is null ? "Battery Boost: unavailable" : $"Battery Boost: supported={st.Value.Supported} enabled={st.Value.Enabled}");
}

static async Task Probe()
{
    foreach (var g in (await CapabilityProbe.RunAsync()).GroupBy(r => r.Area))
    {
        Console.WriteLine($"[{g.Key}]");
        foreach (var r in g) Console.WriteLine($"  {Mark(r.Status)} {r.Item}: {r.Detail}");
    }
    static string Mark(ProbeStatus s) => s switch { ProbeStatus.Ok => "OK  ", ProbeStatus.Limited => "LIM ", ProbeStatus.NeedsAdmin => "ADM ", _ => "--  " };
}

async Task<int> Fan()
{
    switch (a.ElementAtOrDefault(1)?.ToLowerInvariant())
    {
        case null:
        case "status" when a.Count == 2:
            ShowFanStatus();
            return 0;
        case "policy" when a.Count == 4:
            bool ac = a[2].ToLowerInvariant() switch { "ac" => true, "battery" => false, _ => throw new ArgumentException("Choose AC or battery.") };
            CoolingPolicy? policy = a[3].ToLowerInvariant() switch
            {
                "active" => CoolingPolicy.Active,
                "passive" => CoolingPolicy.Passive,
                "default" => null,
                _ => throw new ArgumentException("Choose active, passive or default."),
            };
            Console.WriteLine(ModeManager.SaveCoolingPolicy(ac, policy));
            return 0;
        case "preset" when a.Count == 2:
            ShowThermalPresets();
            return 0;
        case "mode" when a.Count == 3:
        case "preset" when a.Count == 3:
            bool legacy = a[1].Equals("mode", StringComparison.OrdinalIgnoreCase);
            var registry = ThermalPresetRegistry.BuiltIn;
            var selection = registry.Parse(legacy ? $"{HpThermalPresets.ProviderId}:{a[2]}" : a[2]);
            if (registry.Resolve(selection).Preset?.Warning is string warning)
                Console.WriteLine("Warning: " + warning);
            var result = ModeManager.SaveThermalPresetWithResult(AppConfig.Load(), selection);
            SettingsCommand.NotifyTray();
            Console.WriteLine(result.Message);
            return !legacy && (result.Status is ProfileStepStatus.Failed or ProfileStepStatus.Skipped) ? 3 : 0;
        case "experimental" when a.Count == 2:
            Console.WriteLine(ThermalPresetRegistry.BuiltIn.Experimental() is { } experimental
                ? $"Experimental firmware thermal presets: {(experimental.Enabled ? "on" : "off")}. {experimental.Reason}"
                : "Not experimental here: this laptop has a validated firmware thermal provider, or none.");
            return 0;
        case "experimental" when a.Count == 3 && a[2].ToLowerInvariant() is "on" or "off":
            Console.WriteLine(ModeManager.SetExperimentalThermalPresets(a[2].Equals("on", StringComparison.OrdinalIgnoreCase)));
            SettingsCommand.NotifyTray();
            return 0;
        case "trace":
            await FanTrace();
            return 0;
        default:
            Console.Error.WriteLine("Usage: spark fan status | preset [[<provider-id>:]<preset-id>] | mode performance|balanced|cool|quiet|adaptive | experimental [on|off] | policy ac|battery active|passive|default | trace [--seconds N | --etl file] [--csv file]");
            return 2;
    }
}

static void ShowFanStatus()
{
    var cfg = AppConfig.Load();
    var mode = cfg.Find(cfg.CurrentMode);
    var registry = ThermalPresetRegistry.BuiltIn;
    var local = registry.Resolve(null);
    if (local.Status == ThermalPresetResolutionStatus.ExperimentalNotEnabled)
        Console.WriteLine($"Firmware thermal preset: experimental on this laptop and not enabled. {local.Message}");
    else if (local.Provider is { } provider)
    {
        bool hp = provider.Id == HpThermalPresets.ProviderId;
        string live = "run elevated to read";
        if (Elevation.IsElevated)
        {
            var current = registry.ReadCurrent();
            live = current?.Label ?? "no answer";
            if (hp && current is not null)
                live = HpThermalPresets.ToLegacy(new(provider.Id, current.Id))?.ToString() ?? live;
        }
        Console.WriteLine(hp ? $"Fan mode (HP firmware thermal profile): {live}" : $"Thermal preset ({provider.Label}): {live}");
        if (mode is not null)
        {
            var saved = registry.Resolve(mode.ThermalPreset);
            string setting = hp ? "fan mode" : "thermal preset";
            Console.WriteLine($"{mode.Name} {setting}: {saved.Preset?.Label ?? saved.Message}");
        }
    }
    else
    {
        Console.WriteLine("Fan curve: managed by firmware (no supported fan mode interface)");
        Console.WriteLine(local.Message);
    }
    Console.WriteLine($"Windows cooling policy: AC {PowerControl.GetCooling(true)?.ToString() ?? "unavailable"} / battery {PowerControl.GetCooling(false)?.ToString() ?? "unavailable"}");
    if (mode is not null)
        Console.WriteLine($"{mode.Name} cooling settings: AC {mode.CoolingAc?.ToString() ?? "captured default"} / battery {mode.CoolingDc?.ToString() ?? "captured default"}");
    Console.WriteLine("The platform firmware and drivers determine how Windows cooling policy affects the fan.");
    Console.WriteLine("Use 'spark fan trace' to look for Windows ACPI fan RPM events.");
}

static void ShowThermalPresets()
{
    var local = ThermalPresetRegistry.BuiltIn.Resolve(null);
    if (local.Provider is not { } provider || local.Status == ThermalPresetResolutionStatus.ExperimentalNotEnabled)
    {
        Console.WriteLine(local.Message);
        return;
    }

    Console.WriteLine($"Firmware thermal presets for {provider.Label} ({provider.Id})");
    foreach (var preset in provider.Presets)
    {
        Console.WriteLine($"  {preset.Id,-14} {preset.Label}");
        if (preset.Warning is string warning) Console.WriteLine($"    {warning}");
    }
    Console.WriteLine($"Default preset is {provider.DefaultPresetId}.");
    Console.WriteLine($"Use 'spark fan preset {provider.Id}:<preset-id>' to save and apply a preset.");
}

async Task FanTrace()
{
    var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 2; i < a.Count; i += 2)
    {
        string key = a[i].ToLowerInvariant();
        if (key is not ("--seconds" or "--etl" or "--csv") || i + 1 == a.Count ||
            string.IsNullOrWhiteSpace(a[i + 1]) || a[i + 1].StartsWith("--") || !options.TryAdd(key, a[i + 1]))
            throw new UsageException("usage: spark fan trace [--seconds N | --etl file] [--csv file]");
    }

    var source = options.GetValueOrDefault("--etl");
    var seconds = 30;
    if (options.TryGetValue("--seconds", out var value) && (source is not null || !int.TryParse(value, out seconds) || seconds is < 1 or > 120))
        throw new ArgumentException("Choose a capture duration from 1 to 120 seconds or an existing ETL file.");
    var csv = options.GetValueOrDefault("--csv");
    if (csv is not null && File.Exists(csv)) throw new IOException($"CSV already exists: {csv}");

    IReadOnlyList<AcpiFanReading> readings;
    if (source is not null) readings = AcpiFanTrace.Read(source);
    else
    {
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            Console.WriteLine($"Capturing Windows ACPI fan events for {seconds} seconds (Ctrl+C to finish early)…");
            readings = await AcpiFanTrace.CaptureAsync(TimeSpan.FromSeconds(seconds), stop.Token);
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    if (readings.Count == 0) Console.WriteLine("Windows reported no ACPI fan RPM samples in this trace.");
    foreach (var reading in readings) Console.WriteLine($"{reading.Time.ToLocalTime():HH:mm:ss.fff}  {reading.Fan}  {reading.Rpm} RPM");

    if (csv is null) return;
    using var writer = new StreamWriter(File.Open(csv, FileMode.CreateNew));
    writer.WriteLine("time,fan,rpm");
    foreach (var reading in readings)
        writer.WriteLine($"{reading.Time:O},\"{reading.Fan.Replace("\"", "\"\"")}\",{reading.Rpm}");
    Console.WriteLine($"Saved {readings.Count} samples to {csv}.");
}

async Task<int> Load()
{
    const string usage = "usage: spark load [cpu|gpu|gpumem|both|idle] [--seconds N] [--cool-to C]";
    string word = a.Count >= 2 && !a[1].StartsWith("--") ? a[1] : "both";
    var kind = LoadTest.Parse(word) ?? throw new UsageException(usage);
    int secs = LoadTest.DefaultSeconds;
    if (Opt("--seconds") is string given) secs = int.TryParse(given, out var s) ? LoadTest.ClampSeconds(s) : throw new UsageException(usage);
    // The app starts the load with --parent so that it ends with the app, however the app ends.
    System.Diagnostics.Process? parent = null;
    if (int.TryParse(Opt("--parent"), out var pid))
        try { parent = System.Diagnostics.Process.GetProcessById(pid); }
        catch (ArgumentException) { Console.Error.WriteLine($"error: the process that started this load ({pid}) is gone"); return 1; }

    // A load test has to run at full speed wherever it was started from: Windows may otherwise treat a hidden or
    // low-priority process as background work and keep it on the efficiency cores.
    SparkHelper.Core.Power.SelfEfficiency.Set(false);
    double? coolTo = null;
    if (Opt("--cool-to") is string cool)
        coolTo = double.TryParse(cool, NumberStyles.Float, CultureInfo.InvariantCulture, out var c) && c is >= 30 and <= 95 ? c : throw new UsageException(usage);

    var inv = CultureInfo.InvariantCulture;
    using var cts = new CancellationTokenSource();
    ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cts.Cancel(); };
    Console.CancelKeyPress += cancel;
    // Started by the app: a line on stdin, or the app closing its end of the pipe, ends the load early with its result.
    if (parent is not null)
        _ = Task.Run(() => { try { Console.In.ReadLine(); } catch (IOException) { } try { cts.Cancel(); } catch (ObjectDisposedException) { } });
    using var cpu = new CpuStress();
    bool gpuLoad = LoadTest.UsesGpu(kind);
    using var gpu = new GpuStress(streamMemory: kind == LoadKind.GpuMemory);
    using var hub = new SensorHub();
    var samples = new List<SensorSnapshot>();
    var clock = System.Diagnostics.Stopwatch.StartNew();
    double measuredFrom = 0, measured = 0;
    bool failed = false;
    try
    {
        // Runs that start at the same temperature can be compared: a heat-soaked SoC is slower from the first second.
        if (coolTo is double target)
        {
            var waiting = System.Diagnostics.Stopwatch.StartNew();
            double? soc = hub.Sample().MaxThermalC;
            while (soc > target && waiting.Elapsed.TotalSeconds < 180 && !cts.IsCancellationRequested)
            {
                try { await Task.Delay(2000, cts.Token); } catch (OperationCanceledException) { break; }
                soc = hub.Sample().MaxThermalC;
            }
            Console.WriteLine(soc <= target ? $"Start at {F(soc, "0")} C after {waiting.Elapsed.TotalSeconds:0} s of cooling."
                : $"Start at {F(soc, "0")} C: still above {target:0} C after {waiting.Elapsed.TotalSeconds:0} s.");
            if (cts.IsCancellationRequested) return 0;
        }
        if (gpuLoad)
        {
            try { gpu.Start(); }
            catch (InvalidOperationException ex) { Console.Error.WriteLine($"error: GPU load: {ex.Message}"); return 1; }
            Console.WriteLine($"GPU load on {gpu.Adapter}" + (gpu.StreamsMemory ? $", copying between two buffers ({gpu.MemoryMB} MB of GPU memory)" : ""));
        }
        if (kind.HasFlag(LoadKind.Cpu)) cpu.Start(StressTarget.All);
        Console.WriteLine(kind == LoadKind.Idle ? $"No load for {secs} s (baseline readings). Ctrl+C stops it." : $"{LoadTest.Name(kind)} load for {secs} s. Ctrl+C stops it.");
        Console.WriteLine($"    s   CPU W   GPU W  GPU MHz  GPU %   SoC C  CPU M it/s  {(gpu.StreamsMemory ? "  GPU GB/s" : "GPU G it/s")}  GPU limit");
        clock.Restart();
        double lineAt = 0, cpuAt = 0, gpuAt = 0;
        while (clock.Elapsed.TotalSeconds < secs)
        {
            try { await Task.Delay(1000, cts.Token); } catch (OperationCanceledException) { break; }
            if (parent is { HasExited: true }) break;
            if (gpuLoad && gpu.Error is string lost) { Console.Error.WriteLine($"error: GPU load stopped: {lost}"); failed = true; break; }
            var snap = hub.Sample();
            double t = clock.Elapsed.TotalSeconds;
            if (t < LoadTest.RampSeconds) continue;
            if (samples.Count == 0) { cpu.ResetCount(); gpu.ResetCount(); measuredFrom = lineAt = t; cpuAt = gpuAt = 0; }
            samples.Add(snap);
            measured = t - measuredFrom;
            if (t - lineAt < 5) continue;
            double cpuNow = cpu.Blocks * 0.2, gpuNow = gpu.Work, span = Math.Max(t - lineAt, 0.001);
            string cpuRate = kind.HasFlag(LoadKind.Cpu) ? ((cpuNow - cpuAt) / span).ToString("0", inv) : "-";
            string gpuRate = gpuLoad ? ((gpuNow - gpuAt) / span).ToString("0.0", inv) : "-";
            Console.WriteLine($"{t,5:0} {F(snap.Cpu.Power?.Watts, "0.0"),7} {F(snap.Gpu?.PowerW, "0.0"),7} {F(snap.Gpu?.ClockMHz, "0"),8} {F(snap.Gpu?.UtilPct, "0"),6} " +
                $"{F(snap.MaxThermalC, "0"),7} {cpuRate,11} {gpuRate,11}  {snap.Gpu?.ReasonsText ?? "-"}");
            lineAt = t; cpuAt = cpuNow; gpuAt = gpuNow;
        }
    }
    finally
    {
        double cpuDone = cpu.Blocks * 0.2, gpuDone = gpu.Work;
        cpu.Stop(); gpu.Stop();
        Console.CancelKeyPress -= cancel;
        if (samples.Count > 0 && measured > 0)
            Console.WriteLine("Result: " + LoadTest.Result(kind, measured, samples,
                kind.HasFlag(LoadKind.Cpu) ? cpuDone / measured : null, gpuLoad ? gpuDone / measured : null));
    }
    return failed ? 1 : 0;
}

async Task Stress()
{
    var target = (Opt("--target") ?? "all").ToLowerInvariant() switch { "p" or "pcores" => StressTarget.PCores, "e" or "ecores" => StressTarget.ECores, _ => StressTarget.All };
    int secs = int.TryParse(Opt("--seconds"), out var s) ? s : 30;
    using var st = new CpuStress();
    Console.WriteLine($"Stressing {CpuStress.CpusFor(target).Count} logical CPUs ({target}) for {secs}s...");
    st.Start(target);
    await Task.Delay(TimeSpan.FromSeconds(secs));
    st.Stop();
    Console.WriteLine("Done.");
}

async Task RunPowerTest()
{
    int secs = int.TryParse(Opt("--seconds"), out var s) ? s : 30;
    var res = await PowerTest.RunAsync(secs, Console.WriteLine);
    var idle = res.Where(r => r.Phase.StartsWith("idle")).Min(r => r.SystemMedianW);
    Console.WriteLine();
    Console.WriteLine("phase        sysW(avg) sysW(med)  +vs idle  gpuW  cpu%   MHz  maxC");
    foreach (var r in res)
        Console.WriteLine($"{r.Phase,-12} {r.SystemW,8:0.0} {r.SystemMedianW,9:0.0} {r.SystemMedianW - idle,9:+0.0;-0.0} {F(r.GpuW, "0.0"),5} {F(r.CpuUtil, "0"),4} {F(r.FreqMHz, "0"),5} {F(r.MaxTempC, "0"),5}");
    Console.WriteLine("\n'+vs idle' is the system power attributable to that CPU load (fuel-gauge based, +/- a few W).");
}

static void Tune()
{
    var caps = GpuTuning.Capabilities();
    string Y(bool b) => b ? "yes" : "no (driver: NotSupported / locked)";
    Console.WriteLine("GPU (NVML + NVAPI)");
    Console.WriteLine($"  power limit (TGP)          : {Y(caps.PowerLimit)}");
    Console.WriteLine($"  clock offset / curve UV    : {(caps.OffsetsUnlocked ? "yes" : "no (offset range 0..0 by driver policy)")}");
    Console.WriteLine($"  voltage control            : {(caps.VoltageControl ? "yes" : "no (no voltage domains exposed)")}");
    Console.WriteLine($"  clock lock (cap)           : {(caps.ClockLock ? $"yes, {caps.MinMHz}-{caps.MaxMHz} MHz (admin)" : "no")}");
    if (caps.Pstates is { } ps)
        foreach (var c in ps.Clocks.Where(c => c.Domain == 0))
            Console.WriteLine($"    P{c.PState} graphics {c.MinMHz}-{c.MaxMHz} MHz editable={c.Editable} offset range {c.DeltaMinKHz / 1000}..{c.DeltaMaxKHz / 1000} MHz");
    Console.WriteLine("CPU (Windows CPPC, vendor-neutral)");
    Console.WriteLine($"  frequency cap   AC E {PowerControl.GetCpuFreqMax(true)} / P {PowerControl.GetCpuFreqMax(true, true)} MHz (0 = none)");
    Console.WriteLine($"  EPP             AC E {PowerControl.GetEpp(true)} / P {PowerControl.GetEpp(true, true)} (0 = performance)");
    Console.WriteLine($"  max state       AC {PowerControl.GetCpuMax(true)}%   boost {PowerControl.GetBoost(true)}");
    Console.WriteLine("Package power (TDP)        : firmware-owned; not adjustable from Windows on this platform.");
}

async Task RunDrainTest()
{
    var cfg = AppConfig.Load();
    int secs = int.TryParse(Opt("--seconds"), out var s) ? s : 60;
    var profiles = (Opt("--profiles") ?? Opt("--modes") ?? "battery saver,efficient,performance").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    var res = await DrainTest.RunAsync(cfg, profiles, secs, Console.WriteLine);
    Console.WriteLine();
    Console.WriteLine("profile          samples   avg W   median W   est. runtime at this drain");
    foreach (var r in res) Console.WriteLine($"{r.Profile,-16} {r.Samples,7} {r.AvgW,7:0.0} {r.MedianW,10:0.0}   {r.EstHours,5:0.0} h");
}

static void Events()
{
    double hours = 24;
    var argv = Environment.GetCommandLineArgs();
    int hi = Array.IndexOf(argv, "--hours");
    if (hi >= 0 && hi + 1 < argv.Length) double.TryParse(argv[hi + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out hours);
    var bursts = EventReport.Bursts(TimeSpan.FromHours(hours));
    int flaps = EventReport.PowerSourceChanges(TimeSpan.FromHours(hours));
    Console.WriteLine($"Display-driver stalls (live kernel dumps) in the last {hours:0} h: {bursts.Count} bursts, {bursts.Sum(b => b.Events)} dumps. AC/battery changes: {flaps}.");
    foreach (var b in bursts)
    {
        Console.WriteLine($"  {b.Start:MM-dd HH:mm:ss}  {b.Events,3} dumps  {string.Join(", ", b.Codes.Select(EventReport.Describe))}");
        Console.WriteLine($"      before: {(b.Preceding.Count == 0 ? "no power/standby event (GPU workload?)" : string.Join(" · ", b.Preceding.TakeLast(6)))}");
    }
    if (bursts.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine("These are written by Windows when the display driver stalls without a blue screen. On RTX Spark they follow");
        Console.WriteLine("standby exit, AC/battery changes and heavy GPU work, also without SparkHelper. Report them to NVIDIA with the");
        Console.WriteLine(@"dumps in C:\Windows\LiveKernelReports. Many AC/battery changes in seconds = check the USB-C charger/cable.");
    }
}

void MemoryPlanCmd()
{
    var m = UnifiedMemory.Read();
    var fw = AllocationStore.Get(AppConfig.Load(), m).Info;
    double installedGB = Math.Round(m.InstalledGB);
    double? osGB = double.TryParse(Opt("--os-gb"), NumberStyles.Float, CultureInfo.InvariantCulture, out var o) ? o : null;
    double need;
    string label;
    if (Opt("--gpu-gb") is string g) { need = double.Parse(g, CultureInfo.InvariantCulture); label = $"{need:0.#} GB GPU"; }
    else if (Opt("--llm") is string llm)   // e.g. --llm 70 --bits 4 --ctx 32
    {
        double bits = double.TryParse(Opt("--bits"), NumberStyles.Float, CultureInfo.InvariantCulture, out var b) ? b : 4;
        double ctx = double.TryParse(Opt("--ctx"), NumberStyles.Float, CultureInfo.InvariantCulture, out var c) ? c : 8;
        need = MemoryPlanner.EstimateLlmGB(double.Parse(llm, CultureInfo.InvariantCulture), bits, ctx);
        label = $"LLM {llm}B @ {bits}-bit, {ctx}k context ≈ {need:0.#} GB";
    }
    else if (Opt("--preset") is string id && MemoryPlanner.Presets.FirstOrDefault(p => p.Id == id) is { } preset)
    {
        need = preset.GpuGBFor(installedGB);
        label = need >= MemoryPlanner.Maximum ? preset.Name
            : preset.Sized is null ? $"{preset.Name} ({need:0.#} GB)" : $"{preset.Name} ({need:0.#} GB on this {installedGB:0} GB machine)";
    }
    else
    {
        Console.WriteLine($"usage: spark memory plan --preset <id> | --gpu-gb N | --llm <billions> [--bits 4] [--ctx 8]  [--os-gb {MemoryPlanner.DefaultOsReserveGB(installedGB):0}]");
        Console.WriteLine($"Presets, sized for the {installedGB:0} GB installed here:");
        foreach (var p in MemoryPlanner.Presets) Console.WriteLine($"  {p.Id,-9} {p.Name} ({(p.GpuGB >= MemoryPlanner.Maximum ? "max" : $"{p.GpuGBFor(installedGB):0.#} GB")}, {p.Note})");
        return;
    }
    var plan = MemoryPlanner.Plan(m, fw, need, osGB);
    var s = plan.Split;
    Console.WriteLine($"Workload : {label}");
    Console.WriteLine($"Plan     : GPU dedicated {plan.RecommendedMiB} MiB ({s.CarveoutGB:0.#} GB) | Windows RAM {s.OsVisibleGB:0.#} GB | GPU may borrow {s.SharedGB:0.#} GB | CPU-only {s.CpuOnlyGB:0.#} GB{(plan.Fits || need >= MemoryPlanner.Maximum ? "" : "  (does not fully fit)")}");
    Console.WriteLine($"Current  : {fw.ActiveMiB} MiB ({fw.ActiveMiB / 1024.0:0.#} GB)");
    foreach (var n in plan.Notes) Console.WriteLine($"  - {n}");
}

async Task Auto()
{
    var cfg = AppConfig.Update(cfg =>
    {
        if (a.Count >= 2 && a[1] is "on" or "off") cfg.AutoSwitch = a[1] == "on";
        if (Opt("--ac") is string acp) cfg.AcProfile = cfg.Find(acp)?.Name ?? throw new ArgumentException($"No profile '{acp}'.");
        if (Opt("--battery") is string bp) cfg.BatteryProfile = cfg.Find(bp)?.Name ?? throw new ArgumentException($"No profile '{bp}'.");
    });
    bool ac = ModeManager.OnAc();
    Console.WriteLine($"Auto-switch: {(cfg.AutoSwitch ? "on" : "off")}   AC -> {cfg.AcProfile}   battery -> {cfg.BatteryProfile}   (now on {(ac ? "AC" : "battery")}, profile {cfg.CurrentMode})");
    if (!TuningHelper.IsInstalled) Console.WriteLine("Note: the tuning helper is not installed; switching then only happens while the tray app runs (spark service install).");
    if (cfg.AutoSwitch && !cfg.ProfileFor(ac).Equals(cfg.CurrentMode, StringComparison.OrdinalIgnoreCase) && cfg.Find(cfg.ProfileFor(ac)) is { } target)
        foreach (var l in await ModeManager.ApplyAsync(cfg, target, remember: false)) Console.WriteLine($"  {l}");
}

void Service()
{
    string sub = a.Count >= 2 ? a[1].ToLowerInvariant() : "status";
    if (sub == "status")
    {
        Console.WriteLine($"Tuning helper: {(TuningHelper.IsInstalled ? $"installed ({TuningHelper.HelperExe}, task {TuningHelper.FullTaskName})" : "not installed (spark service install)")}");
        // The helper is a copy made at install time: after an update of SparkHelper it is still the old build.
        if (TuningHelper.InstalledVersion is string helperBuild)
            Console.WriteLine($"  build {helperBuild}" + (TuningHelper.UpdateAvailable(Environment.ProcessPath)
                ? "  (older than this spark.exe: run 'spark service install' to update it)" : "  (same as this spark.exe)"));
        var log = Path.Combine(AppConfig.LogFolder, "tuning-helper.log");
        if (File.Exists(log)) foreach (var l in File.ReadLines(log).TakeLast(5)) Console.WriteLine($"  {l}");
        // Runs that change nothing are logged at most once an hour; the latest one is kept in helper-state.json.
        if (HelperState.Load().LastQuietRun is { } quiet && (!File.Exists(log) || quiet.At > File.GetLastWriteTime(log)))
            Console.WriteLine($"  {quiet.At:o} (nothing to change, not logged) {quiet.Result}");
        return;
    }
    if (sub is not ("install" or "uninstall")) throw new UsageException("usage: spark service install|uninstall|status");
    if (!Elevation.IsElevated) { Console.WriteLine(Elevation.RunElevated(Environment.ProcessPath!, new[] { "service", sub })); return; }
    string output = sub == "install" ? TuningHelper.Install(Environment.ProcessPath!) : TuningHelper.Uninstall();
    if (sub == "install" && output.StartsWith("Installed")) output += Environment.NewLine + TuningHelper.ApplyFromConfig();
    if (Opt("--result") is string file) File.WriteAllText(file, output); else Console.WriteLine(output);
}

void GpuClock()
{
    bool reset = Flag("--reset");
    uint? max = uint.TryParse(Opt("--max"), out var mx) ? mx : null;
    uint min = uint.TryParse(Opt("--min"), out var mn) ? mn : 0;
    if (!reset && max is null) throw new UsageException("usage: spark gpu-clock --max MHz [--min MHz] | --reset");
    if (Nvml.GpuHandle() is null) { Console.WriteLine("GPU clock cap unavailable: no NVIDIA GPU answers through NVML on this machine."); return; }
    if (!Elevation.IsElevated)
    {
        var args = new List<string> { "gpu-clock" };
        if (reset) args.Add("--reset"); else { args.AddRange(new[] { "--max", max!.ToString()!, "--min", min.ToString() }); }
        Console.WriteLine(Elevation.RunElevated(Environment.ProcessPath!, args));
        return;
    }
    string output = reset
        ? $"GPU clocks reset: {GpuTuning.Describe(GpuTuning.ResetClocks())}"
        : $"GPU clocks locked to {min}-{max} MHz: {GpuTuning.Describe(GpuTuning.LockClocks(min, max!.Value))} (until reboot or --reset)";
    // A manual change invalidates the helper's "already applied" record.
    HelperState.Set(null);
    if (Opt("--result") is string file) File.WriteAllText(file, output); else Console.WriteLine(output);
}

async Task RunPerfTest()
{
    var cfg = AppConfig.Load();
    var modes = (Opt("--profiles") ?? Opt("--modes") ?? "current").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    int secs = int.TryParse(Opt("--seconds"), out var s) ? s : 40;
    if (double.TryParse(Opt("--cool-to"), NumberStyles.Float, CultureInfo.InvariantCulture, out var cool)) PerfTest.CoolToC = cool;
    if (Opt("--phases") is string ph) PerfTest.PhaseFilter = ph.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    var bat = SensorHub.ReadBattery();
    Console.WriteLine($"Power: {(bat?.AcOnline == false ? "BATTERY" : "AC")}{(PowerControl.EnergySaverOn ? ", Energy Saver ON (power mode is pinned to Efficiency)" : "")}");
    var res = await PerfTest.RunAsync(cfg, modes, secs, !Flag("--no-gpu"), Console.WriteLine);
    Console.WriteLine();
    Console.WriteLine("mode       phase     CPU Mit/s  GPU TFLOPS  GPU W  GPU MHz  CPU MHz  CPU%  SoC C  sysW  GPU limits");
    foreach (var r in res)
        Console.WriteLine($"{r.Mode,-10} {r.Phase,-8} {F(r.CpuMops, "0"),9} {F(r.GpuTflops, "0.00"),10} {F(r.GpuW),6} {F(r.GpuMHz, "0"),8} {F(r.CpuMHz, "0"),8} {F(r.CpuUtil, "0"),5} {F(r.MaxSocC, "0"),6} {F(r.SystemW),5}  {r.ClockLimits}");
    if (res.Count > 0 && modes.Length > 1)
    {
        Console.WriteLine();
        foreach (var phase in res.Select(r => r.Phase).Distinct())
        {
            var b = res.First(r => r.Phase == phase);
            foreach (var r in res.Where(r => r.Phase == phase && r != b))
            {
                string Pct(double? x, double? y) => x is double a && y is double c && c > 0 ? $"{(a / c - 1) * 100:+0.0;-0.0}%" : "-";
                Console.WriteLine($"{r.Mode} vs {b.Mode} ({phase}): CPU {Pct(r.CpuMops, b.CpuMops)}, GPU {Pct(r.GpuTflops, b.GpuTflops)}, GPU power {Pct(r.GpuW, b.GpuW)}");
            }
        }
    }
    if (Opt("--csv") is string csv)
    {
        using var w = new StreamWriter(csv);
        w.WriteLine("mode,phase,on_ac,energy_saver,cpu_mits,gpu_tflops,gpu_w,gpu_mhz,cpu_mhz,cpu_util,max_soc_c,system_w,gpu_limits");
        foreach (var r in res)
            w.WriteLine(string.Join(",", r.Mode, r.Phase, r.OnAc, r.EnergySaver, F(r.CpuMops, "0.0"), F(r.GpuTflops, "0.00"), F(r.GpuW, "0.00"),
                F(r.GpuMHz, "0"), F(r.CpuMHz, "0"), F(r.CpuUtil, "0"), F(r.MaxSocC, "0.0"), F(r.SystemW, "0.0"), r.ClockLimits.Replace(',', '|')));
        Console.WriteLine($"Saved {csv}");
    }
}

static string Code(uint st) => st == 0 ? "OK" : $"failed (0x{st:X})";

static int SelfTest()
{
    int fails = 0;
    void Check(string name, bool ok) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}"); if (!ok) fails++; }

    // console.log shape: "<timestamp> INFO  <component>  <message>  {multi-line JSON}"
    const string log = "2026-11-21 18:41:25.114 INFO  libraries/ConfigStoreService  Reading config file for overrides.json [\"overrides\"]\n" +
        "2026-11-21 18:50:02.501 INFO  GpuMemoryAllocationService  GPU Memory Allocation info received  {\n" +
        "\t\"currentAllocation\": 81920,\n\t\"activeAllocation\": 64000,\n\t\"minAllocation\": 16384,\n\t\"maxAllocation\": 98304,\n" +
        "\t\"defaultAllocation\": 64000,\n\t\"stepAllocation\": 4096,\n\t\"restoreAvailable\": true,\n\t\"restorePending\": false,\n" +
        "\t\"totalSystemMemoryGB\": 128,\n\t\"intelligentCarveoutSupported\": true,\n\t\"currentIntelligentCarveoutEnabled\": false,\n" +
        "\t\"activeIntelligentCarveoutEnabled\": false,\n\t\"note\": \"brace } inside string\"\n}\n" +
        "2026-11-21 18:50:03.000 INFO  Other  something else {\"x\":1}\n";
    var fw = NvAppAllocationLog.Parse(log);
    Check("parses allocation block", fw is not null);
    Check("values in MiB", fw is { ActiveMiB: 64000, CurrentMiB: 81920, MinMiB: 16384, MaxMiB: 98304, StepMiB: 4096 });
    Check("restart pending when current != active", fw?.RestartPending == true);
    Check("timestamp", fw?.LoggedAt == new DateTime(2026, 11, 21, 18, 50, 2, 501));
    Check("options from firmware step", fw?.Options().Count() == 21);

    // Real entry captured from the OmniBook X 14 (NVIDIA app 11.0.9.588, 2026-11-21).
    const string real = "2026-11-21 18:51:19.405 INFO  nvapp/GpuMemoryAllocationService  GPU Memory Allocation info received {\n" +
        "\t\"currentAllocation\": 64000,\n\t\"activeAllocation\": 64000,\n\t\"minAllocation\": 4096,\n\t\"maxAllocation\": 98304,\n" +
        "\t\"defaultAllocation\": 64000,\n\t\"stepAllocation\": 512,\n\t\"restoreAvailable\": false,\n\t\"restorePending\": false,\n" +
        "\t\"totalSystemMemoryGB\": 128,\n\t\"intelligentCarveoutSupported\": true,\n\t\"currentIntelligentCarveoutEnabled\": true,\n" +
        "\t\"activeIntelligentCarveoutEnabled\": true\n} \n2026-11-21 18:51:19.405 INFO  telemetryService  Sending event PluginAPIStatus \n";
    var rf = NvAppAllocationLog.Parse(real);
    Check("real NVIDIA app entry", rf is { ActiveMiB: 64000, MinMiB: 4096, MaxMiB: 98304, StepMiB: 512, IntelligentCarveoutActive: true, RestartPending: false });
    var mr = new MemoryReport(128, 63.9, 40, 62.5, 1, 47.9, null, null, null, null);
    var rows = UnifiedMemory.ProjectOptions(mr, rf).Select(r => (int)Math.Round(r.CarveoutGB * 1024)).ToList();
    Check("what-if rows: round 8 GiB + min/max/active", rows.First() == 4096 && rows.Last() == 98304 && rows.Contains(64000) && rows.Contains(65536) && rows.Count <= 16);
    Check("wrapped shape tolerated", NvAppAllocationLog.Parse("x GPU Memory Allocation info received {\"gpuMemoryAllocationInfo\":{\"activeAllocation\":1,\"stepAllocation\":1}}")?.ActiveMiB == 1);
    Check("absent -> null", NvAppAllocationLog.Parse("nothing here") is null);

    var p = UnifiedMemory.Project(128, 62.5, 1.6);
    Check("NVIDIA split rule matches DXGI on this laptop (47.9 GB shared)", Math.Abs(p.SharedGB - 47.9) < 0.05);

    // Planner: the smallest firmware step that holds the workload, whatever is set now.
    var mrep = new MemoryReport(128, 63.9, 40, 62.5, 1, 47.9, null, null, null, null);
    Check("planner sizes for the workload, not the current split (70B Q4, 48 GB)", MemoryPlanner.Plan(mrep, rf!, 48) is { RecommendedMiB: 49152, IsCurrent: false });
    Check("gaming scales with installed memory (16 / 24 / 32 GB)",
        (MemoryPlanner.GamingGB(32), MemoryPlanner.GamingGB(64), MemoryPlanner.GamingGB(128)) == (16, 24, 32));
    Check("planner picks smallest step that fits (70 GB)", MemoryPlanner.Plan(mrep, rf!, 70).RecommendedMiB == 71680);
    Check("planner caps at OS minimum (max preset)", MemoryPlanner.Plan(mrep, rf!, 1000) is { Fits: false, RecommendedMiB: 98304 });
    var est = AllocationStore.Estimate(mrep);
    Check("estimate for 128 GB SKU matches measured firmware limits", est is { MinMiB: 4096, MaxMiB: 98304, StepMiB: 512, DefaultMiB: 64000 });
    Check("LLM estimate 70B Q4 8k ~ 39.5 GB", Math.Abs(MemoryPlanner.EstimateLlmGB(70, 4) - 39.5) < 0.1);
    return fails == 0 ? 0 : 1;
}

/// <summary>Wrong arguments: the usage line goes to stderr and the exit code is 2 (errors while running are 1).</summary>
sealed class UsageException(string usage) : Exception(usage);
