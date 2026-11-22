# SparkHelper

A lightweight G-Helper-style control tool for **NVIDIA RTX Spark (N1X)** laptops on **Windows on ARM**.
Native ARM64, no kernel driver, no admin rights, no background services.

Developed and tested on an **HP OmniBook X Laptop 14-ks000** (RTX Spark N1X, 20-core CPU / 6144-core GPU, 128 GB).

## What it does

| Area | Feature | How |
|---|---|---|
| Profiles | **Performance**, **Efficient** (default), **Battery Saver** + custom profiles (JSON) | Windows power mode, CPU max state, boost, EPP, CPU frequency cap, GPU clock cap, cooling policy |
| Auto-apply | GPU cap re-applied at logon, on resume and on every profile switch — no UAC after a one-time install | Scheduled task (highest privileges) running `C:\Program Files\SparkHelper\spark.exe apply-tuning` |
| Auto-switch | Plugged in → Efficient, battery → Battery Saver; picking a profile remembers it for the current power source | Same task, triggered by Kernel-Power event 105 (works without the tray app); tray refreshes on `PowerModeChanged` |
| Fan | Active cooling policy in Turbo, Passive in Silent | ACPI `SYSCOOLPOL` power setting |
| Tuning | GPU clock cap (UAC), CPU frequency cap and EPP per mode, capability report (`spark tune`) | NVML `SetGpuLockedClocks`, NVAPI Pstates20 (read), Windows CPPC |
| CPU | Max processor state (AC / battery), boost policy | `powrprof.dll` power-scheme values |
| Sensors | CPU util (P vs E cores), clock, GPU/NPU power, clocks, P-state, clock-limit reasons, SoC thermal zones, system draw | PDH counters, NVML, CPU-set API, battery fuel gauge |
| Memory | Unified-memory split: GPU dedicated carve-out, what the GPU may borrow, CPU-only RAM, DXGI budgets, what-if table | DXGI + NVML + NVIDIA's published split rule |
| NVIDIA | Battery Boost on/off | NVIDIA app's local MCP server |
| System | Keep running with lid closed, CSV sensor logging, restore Windows defaults | power scheme, local files |
| Diagnostics | `spark probe`, `spark stress`, `spark powertest` (per-cluster CPU watts on battery) | see `docs/RESEARCH.md` |

### Not (yet) possible on this platform — honestly reported in the UI

* **Package power limit / TDP override, GPU undervolt/overclock** — the N1X driver reports power limits and VF offsets as `NotSupported` (NVML) and an offset range of 0..0 with no voltage domains (NVAPI); the firmware owns the shared package budget. SparkHelper offers the levers that do work (GPU clock cap, CPU frequency cap, EPP) and re-checks on every run in case a later driver unlocks more.
* **Fan curve** — EC-managed. Windows only sees a generic ACPI fan; NVML has no fan.
* **Changing the RAM/VRAM split** — only via the NVIDIA app (System › Advanced › GPU Memory Allocation, applied at restart). SparkHelper shows the live split, the firmware's allowed range/step and any pending restart (read from the NVIDIA app's log), and opens the app. A direct bridge was investigated and is not possible through a supported route — see `docs/RESEARCH.md`.

## Profiles

| Profile | Power mode | EPP (AC/bat) | CPU cap (AC/bat) | GPU cap | Cooling | Measured (AC) |
|---|---|---|---|---|---|---|
| Performance | Best performance | 0 / 10 | none | none | Active | top throughput, SoC to 98 °C |
| **Efficient** (default) | Best performance | 25 / 40 | 3000 / 2600 MHz | 1500 MHz | Active | CPU −17 % at −24 °C; GPU ~+30 % TFLOPS/W vs untuned |
| Battery Saver | Best efficiency | 80 / 100 | 2000 / 1800 MHz | 900 MHz | Passive | GPU ~22 W under full load |

The old Silent / Balanced / Turbo modes were removed: the sweep (docs/RESEARCH.md) showed untuned Balanced matched Performance's
throughput at worse efficiency and heat, and the tuned profiles dominate the rest. "Restore Windows defaults" gives untuned behaviour.
GPU caps need the tuning helper: `spark service install` (one UAC prompt) or Tuning › Install helper.

## Usage

Tray app: run `SparkHelper.exe` (left-click the tray icon to toggle the window, right-click for modes). `--tray` starts hidden.

CLI:

```
spark status                       one-shot overview
spark monitor --csv log.csv        live sensors (1 Hz)
spark mode efficient               apply a profile (performance | efficient | "battery saver" | custom)
spark service install              one-time: auto-apply GPU caps at logon/resume/profile switch (UAC once)
spark auto on --ac efficient --battery "battery saver"
                                   auto-switch profiles on AC/battery change
spark cpu --max 80 --dc 60         cap CPU max state
spark cpu --freq-max 2600 --epp 20 CPU frequency cap (MHz, 0 = none) and energy/performance preference
spark gpu-clock --max 1500         cap GPU clock (UAC, until reboot); --reset to undo
spark tune                         what this driver/CPU allows (power limit, offsets, voltage, caps)
spark lid nothing                  keep running when the lid closes
spark battery-boost on
spark memory                       unified-memory split + what-if table
spark probe                        what this machine exposes
spark powertest --seconds 30       on battery: idle / E / P / all-core system watts
spark perftest --modes turbo,balanced --seconds 30
                                   throughput per mode (CPU-only, GPU-only, both); each phase starts below 60 C
                                   GPU load = tools/gpu_load.py in WSL (CUDA PyTorch venv at /opt/bench)
spark restore                      undo everything (values captured on first run)
spark selftest                     parser / memory-rule checks
```

Config and logs: `%APPDATA%\SparkHelper\` (`config.json` holds modes and the captured Windows defaults).

## Build

Requires the .NET 10 SDK (arm64).

```
dotnet build SparkHelper.slnx -c Release
dotnet publish src/SparkHelper.App -c Release -p:PublishSingleFile=true --self-contained   # runs without .NET installed
dotnet publish src/SparkHelper.Cli -c Release -p:PublishSingleFile=true --self-contained
```

Build output goes to `%LOCALAPPDATA%\shb\SparkHelper` (see `Directory.Build.props`; long paths are disabled on the dev machine).

## Layout

```
src/SparkHelper.Core   hardware access (no UI): Native/, Sensors/, Power/, Memory/, NvApp/, Fan/, Diagnostics/, Config/
src/SparkHelper.Cli    `spark` command-line tool
src/SparkHelper.App    WinForms tray app
docs/RESEARCH.md       platform findings and case studies (G-Helper, all-smi, wattop, gputaskman, rtx-spark-ai-control)
```

Private project — not published.
