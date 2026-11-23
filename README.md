<p align="center"><img src="assets/brand/logo.svg" width="128" alt="SparkHelper logo"></p>

# SparkHelper

**Lightweight control tool for NVIDIA RTX Spark (N1X) laptops on Windows on Arm** — in the spirit of
[G-Helper](https://github.com/seerge/g-helper): one small native app instead of heavy vendor software.

Native ARM64 · no kernel driver · no background service besides an optional tiny task · no telemetry · vendor-neutral
core (NVIDIA driver and Windows interfaces, so it works across RTX Spark laptops), plus an optional firmware fan mode
on laptops whose OEM interface it recognises (HP today).

![SparkHelper](docs/images/screenshot.png)

> SparkHelper is an independent community project. It is **not affiliated with, endorsed by or supported by NVIDIA,
> Microsoft or any laptop manufacturer.** "NVIDIA" and "RTX" are trademarks of NVIDIA Corporation.

## Features

| | |
|---|---|
| **Profiles** | **Performance**, **Efficient** (default) and **Battery Saver**, each tuning Windows power mode, CPU energy preference, CPU and GPU clock caps and cooling policy. Add your own in `config.json`. |
| **Fan / cooling** | Per-profile **firmware fan mode** where the laptop exposes one (HP thermal profile: Performance, Balanced, Cool, Quiet, Adaptive). Performance uses the firmware's Performance fan table, which measured ~13 % more heat removed at the same temperature. Also sets the Windows cooling policy for AC and battery. [Fan control](docs/FAN.md) |
| **Sustained performance** | Explains why the HP N1X GPU drops from ~55 W to ~28 W a few minutes into a long job (HP's platform power policy, reproduced on Windows), shows NVPCF health, power history and the bottleneck, and offers an opt-in, guarded controller that re-sends HP's thermal profile to keep the full budget (dry run until you approve). [Sustained performance](docs/SUSTAINED.md) |
| **Auto-switch** | Plugged in → Efficient, battery → Battery Saver. Picking a profile remembers it for the current power source. |
| **GPU clock cap** | The practical "undervolt" on N1X: lower clock → lower voltage point → ~25–30 % more work per watt. Applied without UAC prompts by the optional tuning helper. |
| **Sensors** | CPU load (performance vs efficiency cores), CPU watts (P/E cores) from Windows energy rails or NVIDIA FrameView, no NVIDIA app needed, GPU/NPU power, clocks and throttle reasons, SoC temperature, whole-system draw on battery, live graphs, CSV logging. |
| **Unified memory** | Shows the RAM/VRAM split, the firmware's allowed range and pending restarts, and a **memory planner** that recommends a split for a workload (e.g. "70B LLM at 4-bit"). |
| **Hover ball** | Floating live-stats bubble: total watts with CPU and GPU watts below (or cycling through them every 3 s; right-click → Show), SoC temperature ring in the profile colour. Click = next profile, drag = move (snaps to edges), double-click = open. |
| **Battery** | Health (wear %, cycles), runtime estimate, `spark draintest` measures idle drain per profile on battery. |
| **Diagnostics** | Display-driver stall alerts and `spark events` (see [FAQ](docs/FAQ.md#the-screen-freezes--goes-black-for-a-moment)), capability probe, perf/power tests. |
| **Extras** | NVIDIA Battery Boost toggle, keep running with the lid closed, optional auto refresh rate (60 Hz in Battery Saver), start with Windows, profile hotkey (Ctrl+Alt+Shift+P), on-screen notice, full CLI (`spark`). |

### What is *not* possible (yet)

The N1X firmware manages package power and chassis cooling. There is no free-form fan curve: SparkHelper selects among the firmware's own fan tables (HP thermal profile), and the generic ACPI fan-level method has no effect on the HP OmniBook X. Run `spark tune` to check GPU tuning capabilities. Use the NVIDIA app to change the RAM/VRAM split, and SparkHelper to plan it and see the result. [Research notes](docs/RESEARCH.md) · [Fan investigation](docs/FAN.md)

## Install

1. Download `SparkHelper-<version>-win-arm64.zip` from [Releases](../../releases) (or the tiny `-fx` zip if you have the
   [.NET 10 Desktop Runtime for Arm64](https://dotnet.microsoft.com/download/dotnet/10.0)).
2. Extract to a folder you keep, e.g. `%LOCALAPPDATA%\Programs\SparkHelper`, and run `SparkHelper.exe`.
3. Optional, recommended: **Tuning › Install helper** (one UAC prompt) so GPU caps and auto-switch apply at logon, on
   resume and on AC/battery change without further prompts.
4. Optional: **System › Start with Windows**.

Uninstall: Tuning › Remove (or `spark service uninstall`), untick Start with Windows, delete the folder and
`%APPDATA%\SparkHelper`. **System › Restore Windows defaults** puts every changed power setting back first.

## Profiles

| Profile | Power mode | EPP (AC/bat) | CPU cap (AC/bat) | GPU cap | Cooling | Measured on AC |
|---|---|---|---|---|---|---|
| Performance | Best performance | 0 / 10 | none | none | Active | top throughput, SoC to 98 °C |
| **Efficient** | Best performance | 25 / 40 | 3000 / 2600 MHz | 1500 MHz | Active | CPU −17 % at −24 °C; GPU ~+30 % TFLOPS/W |
| Battery Saver | Best efficiency | 80 / 100 | 2000 / 1800 MHz | 900 MHz | Passive | GPU ~22 W at full load |

Numbers from an HP OmniBook X 14 (N1X, 128 GB); see [docs/RESEARCH.md](docs/RESEARCH.md). Run `spark perftest` to measure
your own machine.

## CLI

```
spark status                        one-shot overview
spark settings schema               machine-readable settings, accepted values and command syntax
spark settings get                  saved settings, hardware capabilities and live Windows readback
spark monitor --csv log.csv         live sensors (1 Hz)
spark mode efficient                apply a profile (performance | efficient | "battery saver" | custom)
spark auto on --ac efficient --battery "battery saver"
spark memory                        RAM/VRAM split, firmware range, what-if table
spark memory plan --llm 70 --bits 4 --ctx 32
spark tune                          what this driver/CPU allows
spark cpu --freq-max 2600 --epp 20  CPU frequency cap / energy preference
spark gpu-clock --max 1500          GPU clock cap (UAC unless the helper is installed); --reset
spark service install|uninstall|status
spark probe                         which hardware interfaces this machine exposes
spark fan status                    firmware fan mode, Windows and profile cooling policy
spark fan mode performance          current profile's firmware fan mode (performance|balanced|cool|quiet|adaptive)
spark fan policy battery passive   set the current profile's battery cooling policy
spark fan trace --seconds 30 --csv fan-rpm.csv
spark perftest --modes performance,efficient
spark draintest                     on battery: idle drain + runtime per profile
spark events                        display-driver stalls and what preceded them
spark restore                       undo every Windows setting SparkHelper changed
spark sustained status              HP N1X power-policy diagnosis: NVPCF, telemetry, bottleneck, controller
spark sustained bench --label base --minutes 30 --gemm   sustained-run telemetry with 2/5/10/15/30 min checkpoints
spark undervolt probe               read-only GPU voltage / V-F curve / offset capability report
spark selftest                      (unit tests: dotnet test)
```

### Agent and automation controls

Use `spark settings schema` to discover writable keys and accepted values. Use `spark settings get` to inspect
profile names, saved preferences, live Windows readback and the installed tuning helper. Installed copies have
`spark.exe` beside `SparkHelper.exe`. Use that full path if the CLI is outside `PATH`.

```powershell
$spark = "$env:LOCALAPPDATA\Programs\SparkHelper\spark.exe"
& $spark settings get
'{"stallAlerts":true}' | & $spark settings set
'{"eppDc":65,"coolingDc":"active"}' | & $spark settings set --profile Efficient
& $spark settings apply Efficient
```

Pass one JSON object to `set` over stdin. A patch updates only the keys it contains. A saved profile edit takes
effect the next time the profile is applied. The tuning helper can pick up a saved GPU cap or fan mode for the
current profile on a scheduled run. `apply` applies the whole named profile and remembers it for the current
power source, like clicking a profile in the app. The tray updates in the same Windows session.

Each command writes one JSON object with `schemaVersion`, `command`, `status` and `data`. Exit code 0 means the
command succeeded or accepted queued helper work. Exit code 2 means invalid input, 3 means a profile apply
had skipped or failed steps, and 1 means an execution error. Inspect `data.steps` on apply. A `queued` step
means Task Scheduler accepted the request. Use `spark service status` to check its later GPU and fan
results. `get` reports the last recorded GPU cap request with its timestamp. Live firmware fan mode readback
requires elevation and a responding HP firmware interface.

## Documentation

- [Architecture](docs/ARCHITECTURE.md) · [Compatibility](docs/COMPATIBILITY.md) · [FAQ](docs/FAQ.md) · [Research notes](docs/RESEARCH.md) · [Fan investigation](docs/FAN.md) · [Sustained performance](docs/SUSTAINED.md) · [GPU undervolt](docs/UNDERVOLT.md)
- [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md) · [Changelog](CHANGELOG.md)

## Build

Requires the .NET 10 SDK (Arm64) on Windows on Arm.

```
dotnet build SparkHelper.slnx
dotnet run --project src/SparkHelper.Cli -- status
./build/release.ps1          # dist/SparkHelper-<ver>-win-arm64(.zip|-fx.zip) + SHA256SUMS.txt
```

If long paths are disabled on your machine, set `SPARKHELPER_ARTIFACTS` to a short folder (e.g. `C:\shb`) before building.

## License

To be decided before the first public release.
