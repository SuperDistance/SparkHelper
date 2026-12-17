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
| `Platform/` | Built-in firmware providers and their registry: thermal presets, firmware-interface detection, the validated-model check | A vendor interface per provider (today HP BIOS WMI) |
| `Sustained/` | Platform identity, sustained-performance providers and registry, the guarded controller, telemetry and diagnostics | The provider's firmware call on validated hardware, Windows event data, NVIDIA and Windows sensors |
| `Service/` | Elevated tuning helper install / apply | Task Scheduler (`schtasks /xml`) |
| `Diagnostics/` | probe, CPU stress, power and performance tests | WSL + PyTorch for GPU load |
| `Update/` | Version comparison, latest-release lookup, verified download, file swap with rollback | GitHub REST API (`releases/latest`), release downloads over HTTPS |
| `Config/` | `config.json` model, versioned migrations, captured Windows defaults | `%APPDATA%\SparkHelper` |

## Laptop-specific code

Everything tied to one vendor, model or firmware sits behind two registries of built-in providers:
`ThermalPresetRegistry` (`IThermalPresets`: the firmware's own fan and power modes) and `SustainedProviderRegistry`
(`ISustainedProvider`: the re-send controller's detection, sensors and recovery rules). The tray app, the CLI and the
elevated helper resolve the same registries, and the helper resolves again in its own process before any write.

A provider decides from `PlatformIdentity` (maker, model, board, BIOS, architecture, firmware interfaces found), so
tests can describe any laptop. Three levels follow from it:

| Level | Meaning | What SparkHelper does |
|---|---|---|
| Validated | The provider's values were measured on this exact model (and, for sustained performance, this firmware) | Works without extra steps. Sustained-performance writes still need the user's approval. |
| Experimental | The firmware interface is present, on a model nobody measured | No firmware call until the user opts in for this laptop. |
| Unavailable | No provider knows this laptop | The control is disabled with the reason. |

Providers are compiled in, never loaded from a file. [Add support for your laptop](THERMAL-PROVIDERS.md) · [What runs where](COMPATIBILITY.md)

## Design rules

1. **Shared interfaces.** The tray app and CLI use NVIDIA driver and Windows APIs for their common features. The Windows release runs in user space. HP firmware controls are an optional platform extension.
2. **Capability checks.** `spark probe` and `spark tune` report interfaces found at runtime. Experimental sustained-performance writes additionally require a validated model, board and firmware. [Compatibility](COMPATIBILITY.md)
3. **Least privilege.** The tray app normally runs as the user. GPU clock locks and HP firmware commands require administrator access. The optional tuning helper is a protected copy of `spark.exe` in Program Files, launched by a scheduled task whose action is fixed. [Security policy](../SECURITY.md)
4. **Reversible profiles.** The app captures Windows power settings on first run. Restore reapplies the captured settings and queues GPU and HP fan defaults when the helper is installed. GPU clock locks also reset on reboot. [Restore and removal](../README.md#restore-update-remove)
5. **Tray polling.** The app slows sensor polling when hidden and releases the CPU power source when the window, hover ball and CSV logging are all inactive.

## Thermal preset providers

The tray, CLI and privileged helper share a registry of built-in thermal preset providers. A saved preset identifies its provider and preset. Each process resolves it against the hardware it detects. On an unmatched machine, profile application can still apply Windows settings and report the thermal step as skipped. Sustained performance resolves a separate provider for firmware validation, sensors, decline detection and recovery. The elevated helper checks the local provider against the request and saved approval before dispatch. [Adding a thermal preset provider](THERMAL-PROVIDERS.md)

## Config migrations

`AppConfig.ConfigVersion` (currently 10) is bumped whenever defaults change shape. Migrations run in order when a config is loaded:

- v2 cooling policy per profile, v3 EPP and CPU frequency cap per profile: filled into built-in profiles that were not customised.
- v4 tuned profiles replace the old Silent, Balanced and Turbo profiles. Custom profiles are kept after the built-in ones.
- v5 per-power-source profiles with auto-switch.
- v6 shorter built-in descriptions (only text the user did not edit), v7 HP firmware fan mode for the Performance profile.
- v8 CPU values captured after a profile was applied are replaced by the power scheme's Windows defaults.
- v9 the sustained-performance trigger hold goes from 20 to 10 seconds, only if it was still 20.
- v10 the charger pause goes from the old 10 W default to off. A rate the user chose stays.

Custom profiles are never discarded.
