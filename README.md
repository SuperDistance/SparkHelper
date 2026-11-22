# SparkHelper

A lightweight G-Helper-style control tool for **NVIDIA RTX Spark (N1X)** laptops on **Windows on ARM**.
Native ARM64, no kernel driver, no admin rights, no background services.

Developed and tested on an **HP OmniBook X Laptop 14-ks000** (RTX Spark N1X, 20-core CPU / 6144-core GPU, 128 GB).

## What it does

| Area | Feature | How |
|---|---|---|
| Modes | Silent / Balanced / Turbo + custom modes (JSON) | Windows power-mode overlay + CPU max state + boost policy + ACPI cooling policy |
| Fan | Active cooling in Turbo, HP BIOS "Fan Always On" | `SYSCOOLPOL` power setting; HP InstrumentedBIOS `SetBIOSSetting` (UAC) |
| CPU | Max processor state (AC / battery), boost policy | `powrprof.dll` power-scheme values |
| Sensors | CPU util (P vs E cores), clock, GPU/NPU power, clocks, P-state, clock-limit reasons, SoC thermal zones, system draw | PDH counters, NVML, CPU-set API, battery fuel gauge |
| Memory | Unified-memory split: GPU dedicated carve-out, what the GPU may borrow, CPU-only RAM, DXGI budgets, what-if table | DXGI + NVML + NVIDIA's published split rule |
| NVIDIA | Battery Boost on/off | NVIDIA app's local MCP server |
| System | Keep running with lid closed, CSV sensor logging, restore Windows defaults | power scheme, local files |
| Diagnostics | `spark probe`, `spark stress`, `spark powertest` (per-cluster CPU watts on battery) | see `docs/RESEARCH.md` |

### Not (yet) possible on this platform — honestly reported in the UI

* **Package power limit / TDP** — owned by firmware (45–80 W class on N1X laptops). NVML reports `NotSupported` for every power-limit query.
* **Fan curve** — EC-managed. Windows only sees a generic ACPI fan; NVML has no fan.
* **Changing the RAM/VRAM split** — only via the NVIDIA app (System › Advanced › GPU Memory Allocation, applied at restart). SparkHelper shows the live split, the firmware's allowed range/step and any pending restart (read from the NVIDIA app's log), and opens the app. A direct bridge was investigated and is not possible through a supported route — see `docs/RESEARCH.md`.

## Usage

Tray app: run `SparkHelper.exe` (left-click the tray icon to toggle the window, right-click for modes). `--tray` starts hidden.

CLI:

```
spark status                       one-shot overview
spark monitor --csv log.csv        live sensors (1 Hz)
spark mode turbo                   apply a mode
spark cpu --max 80 --dc 60         cap CPU max state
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
