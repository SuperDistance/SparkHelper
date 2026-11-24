# Architecture

```
SparkHelper.exe (tray, WinForms)      spark.exe (CLI)            Scheduled task \SparkHelper\ApplyTuning
        │                                   │                     (highest privileges; logon, resume,
        └──────────────┬────────────────────┘                      AC/battery change, on demand)
                       ▼                                                    │ runs
              SparkHelper.Core  ◄──────────────────────── C:\Program Files\SparkHelper\spark.exe apply-tuning
```

## Projects

| Project | Role |
|---|---|
| `SparkHelper.Core` | All hardware access, no UI. Safe to call from both executables. |
| `SparkHelper.Cli` (`spark.exe`) | Commands, diagnostics, and the elevated helper entry point (`apply-tuning`, `service`, `gpu-clock`). |
| `SparkHelper.App` (`SparkHelper.exe`) | Tray app: profile buttons, sensors, tuning, memory planner, OSD, hotkey. |

## Core modules

| Folder | Contents | Interfaces used |
|---|---|---|
| `Native/` | P/Invoke declarations; DXGI via raw vtables; read-only NVAPI | `nvml.dll`, `nvapia64.dll`, `dxgi.dll`, `pdh.dll`, `powrprof.dll`, kernel32 |
| `Sensors/` | `SensorHub` (one sample of everything), NVML wrapper, PDH wrapper, CPU topology | NVML, PDH, `GetSystemCpuSetInformation`, `CallNtPowerInformation` |
| `Power/` | Windows power settings, profiles (`ModeManager`) | power overlays, `SYSCOOLPOL`, `PERFBOOSTMODE`, `PROCTHROTTLEMAX`, `PROCFREQMAX`, `PERFEPP`, lid action |
| `Tuning/` | GPU capability reports, voltage telemetry and clock cap | NVML `SetGpuLockedClocks`, read-only NVAPI queries |
| `Memory/` | Unified-memory model, firmware allocation store, planner | DXGI `QueryVideoMemoryInfo`, NVML memory, NVIDIA's published split rule |
| `NvApp/` | NVIDIA app integration (optional) | local MCP server (Battery Boost), NVIDIA app log (allocation info) |
| `Platform/`, `Sustained/` | HP firmware fan mode and optional controller, battery temperature and sustained-load diagnostics | HP BIOS WMI on compatible hardware, Windows event data, NVIDIA and Windows sensors |
| `Service/` | Elevated tuning helper install / apply | Task Scheduler (`schtasks /xml`) |
| `Diagnostics/` | probe, CPU stress, power and performance tests | WSL + PyTorch for GPU load |
| `Config/` | `config.json` model, versioned migrations, captured Windows defaults | `%APPDATA%\SparkHelper` |

## Design rules

1. **Shared interfaces.** The tray app and CLI use NVIDIA driver and Windows APIs for their common features. The Windows release runs in user space. HP firmware controls are an optional platform extension.
2. **Capability checks.** `spark probe` and `spark tune` report interfaces found at runtime. Experimental sustained-performance writes additionally require a validated model, board and firmware. [Compatibility](COMPATIBILITY.md)
3. **Least privilege.** The tray app normally runs as the user. GPU clock locks and HP firmware commands require administrator access. The optional tuning helper is a protected copy of `spark.exe` in Program Files, launched by a scheduled task whose action is fixed. [Security policy](../SECURITY.md)
4. **Reversible profiles.** The app captures Windows power settings on first run. Restore reapplies the captured settings and queues GPU and HP fan defaults when the helper is installed. GPU clock locks also reset on reboot. [Restore and removal](../README.md#restore-update-or-remove)
5. **Tray polling.** The app slows sensor polling when hidden and releases the CPU power source when the window, hover ball and CSV logging are all inactive.

## Thermal preset providers

The tray, CLI and privileged helper share a registry of built-in thermal preset providers. A saved preset identifies its provider and preset. Each process resolves it against the hardware it detects. On an unmatched machine, profile application can still apply Windows settings and report the thermal step as skipped. Sustained performance resolves a separate provider for firmware validation, sensors, decline detection and recovery. The elevated helper checks the local provider against the request and saved approval before dispatch. [Adding a thermal preset provider](THERMAL-PROVIDERS.md)

## Config migrations

`AppConfig.ConfigVersion` is bumped whenever defaults change shape (v2 cooling policy, v3 EPP/frequency cap,
v4 tuned profiles, v5 auto-switch). Each migration only fills missing values and never discards custom profiles.
