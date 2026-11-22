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
| `Tuning/` | GPU capability report and clock cap | NVML `SetGpuLockedClocks`, NVAPI `GetPstates20` (read) |
| `Memory/` | Unified-memory model, firmware allocation store, planner | DXGI `QueryVideoMemoryInfo`, NVML memory, NVIDIA's published split rule |
| `NvApp/` | NVIDIA app integration (optional) | local MCP server (Battery Boost), NVIDIA app log (allocation info) |
| `Service/` | Elevated tuning helper install / apply | Task Scheduler (`schtasks /xml`) |
| `Diagnostics/` | probe, CPU stress, power and performance tests | WSL + PyTorch for GPU load |
| `Config/` | `config.json` model, versioned migrations, captured Windows defaults | `%APPDATA%\SparkHelper` |

## Design rules

1. **Vendor-neutral.** Only NVIDIA driver and Windows interfaces; nothing OEM-specific, no kernel drivers.
2. **Probe, don't assume.** Capabilities are detected at runtime (`spark probe`, `spark tune`); unsupported features say so.
3. **Least privilege.** Everything runs as the user except the GPU clock cap. The elevated part is a copy of `spark.exe`
   in Program Files (admin-write-only) started by a task that only reads numbers from the user's config and clamps them.
4. **Reversible.** Windows values are captured on first run; `Restore Windows defaults` undoes every change; GPU clock
   locks reset on reboot.
5. **Cheap in the tray.** 3 s polling while hidden, no UI work, cached expensive reads (target < 1 % of one core).

## Config migrations

`AppConfig.ConfigVersion` is bumped whenever defaults change shape (v2 cooling policy, v3 EPP/frequency cap,
v4 tuned profiles, v5 auto-switch). Each migration only fills missing values and never discards custom profiles.
