<p align="center"><img src="assets/brand/logo.svg" width="112" alt="SparkHelper logo"></p>

<h1 align="center">SparkHelper</h1>

<p align="center">
  <b>Power profiles, live power readings and unified-memory planning for NVIDIA RTX Spark (N1X) laptops.</b><br>
  A native Windows on Arm tray app and command line, inspired by G-Helper.
</p>

<p align="center">
  <a href="../../actions/workflows/ci.yml"><img src="https://github.com/SuperDistance/SparkHelper/actions/workflows/ci.yml/badge.svg" alt="CI status"></a>
  <img src="https://img.shields.io/badge/Windows%2011-Arm64-0078D4" alt="Windows 11 on Arm64">
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-2ea44f" alt="MIT license"></a>
</p>

<p align="center">
  <b><a href="https://github.com/SuperDistance/SparkHelper/releases/latest">⬇ Download for Windows Arm64</a></b> ·
  <a href="#install">Install</a> · <a href="#which-profile-should-you-use">Which profile?</a> · <a href="#features">Features</a> · <a href="docs/CLI.md">CLI</a> · <a href="docs/FAQ.md">FAQ</a> · <a href="#get-help">Get help</a>
</p>

<p align="center">
  <a href="docs/images/screenshot.png"><img src="docs/images/screenshot.png" width="465" alt="SparkHelper dashboard showing the GitHub button, the Always on top switch, three power profiles, live readings, sustained performance on and armed, and unified memory."></a>
</p>

*The dashboard on an HP OmniBook X 14. Use **Always on top** to watch it alongside a workload. The battery tile shows charge when plugged in and switches to **System draw** when the discharging battery reports watts. The **Sustained performance** row shows what the sustained-performance controller is doing and opens its window. Hover over a profile card to see what it sets, and over a tile, toggle or setting for an explanation. Ctrl+1 to Ctrl+3 apply the profiles.*

- **Three profiles, one click.** Performance, Efficient and Battery Saver set the Windows power mode, CPU and GPU clock caps and cooling together, and can switch by themselves when you plug in or unplug.
- **See where the watts go.** CPU, GPU and whole-laptop draw, SoC temperature and the limit that holds the GPU back, in the dashboard or a small floating ball.
- **Plan unified memory.** See how much memory to reserve for the GPU for games or a local model, sized for the memory your laptop has.
- **Test and tune.** A built-in CPU and GPU load test, power history and diagnostics for sustained workloads.
- **Script it.** Everything is also in `spark.exe`, with JSON output.

Developed and measured on one laptop, the HP OmniBook X 14-ks000 (128 GB). Features that use only Windows and the NVIDIA driver run on any RTX Spark laptop. Anything tied to one model or firmware is off, or opt-in and labelled experimental, everywhere else. [What runs where](docs/COMPATIBILITY.md)

> **Use at your own risk.** SparkHelper changes Windows power settings and GPU clock limits, and on supported HP firmware it sends the same undocumented thermal-profile command HP's own software uses. It is not made, tested or endorsed by HP or NVIDIA, and it comes with no warranty ([MIT license](LICENSE)). Every change can be undone with **Restore Windows defaults**. Firmware and GPU clock writes happen only through the tuning helper you install with administrator approval, or from an elevated command. The sustained-performance controller stays monitor-only until you approve it on validated firmware.

## Which profile should you use?

**On battery, pick Efficient.** Under every full load we tested it was as fast as Performance, and in light use it drew about half the power: 16 W against 31 W. Battery Saver is the most frugal of the three and gives up speed for it.

| You want | Profile | Measured on battery |
|---|---|---|
| Full speed while plugged in | Performance | No caps, maximum boost. In light use on battery it drew 31 W: an estimated 2.6 hours from a full charge. |
| The same speed for less power | **Efficient** | 100 to 106 % of Performance under full CPU, GPU and LLM loads, 95 % on one core. 16 W in light use: an estimated 4.9 hours. |
| The longest runtime | Battery Saver | 10 W in light use: an estimated 7.9 hours, and 36 % more CPU work per watt-hour. 56 to 75 % of the speed under load, 39 % on one core, and no gain per watt-hour for GPU or LLM work. |

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/chart-speed-dark.svg">
  <img src="docs/images/chart-speed-light.svg" width="760" alt="Bar chart of speed by profile on battery. All CPU cores: 624, 636 and 352 million iterations per second for Performance, Efficient and Battery Saver. One CPU core: 100, 95 and 39 percent. GPU compute: 66, 69 and 42 billion iterations per second. LLM prompt read: 1,812, 1,921 and 1,359 tokens per second. LLM generation: 112, 114 and 76 tokens per second.">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/chart-draw-dark.svg">
  <img src="docs/images/chart-draw-light.svg" width="760" alt="Bar chart of system draw by profile on battery. Light use: 31, 16 and 10 watts for Performance, Efficient and Battery Saver. All CPU cores busy: 40, 39 and 17 watts. GPU busy: 36, 36 and 23 watts. CPU and GPU busy: 48, 48 and 31 watts. LLM generation: 64, 64 and 46 watts.">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/chart-efficiency-dark.svg">
  <img src="docs/images/chart-efficiency-light.svg" width="760" alt="Bar chart of what a charge buys relative to Performance. Estimated runtime in light use: 2.6, 4.9 and 7.9 hours for Performance, Efficient and Battery Saver. CPU work per watt-hour: 1.00, 1.05 and 1.36 times. GPU work per watt-hour: 1.00, 1.05 and 0.99 times. LLM tokens per watt-hour: 1.00, 1.02 and 0.96 times.">
</picture>

How to read these numbers:

- **Why Efficient costs no speed under load.** On battery the firmware holds the CPU near 22 W and the GPU near 20 W in every profile. Efficient's clock caps sit just above those limits, so they only bite in light use, where Performance keeps the busy cores at top clock.
- **Battery Saver makes GPU and LLM jobs slower, not cheaper.** The three profiles do the same GPU work per watt-hour within 5 %, and Battery Saver produced 4 % fewer LLM tokens per watt-hour than Performance. For CPU work it does 36 % more per watt-hour.
- **Local LLM.** Qwen3.8-Flash-Next on a [Basalt](https://github.com/SuperDistance/basalt-rtx-spark) server read a 12.4K-token prompt at 1,812, 1,921 and 1,359 tokens/s. It generated at 112, 114 and 76 tokens/s while the laptop drew 64, 64 and 46 W: about 6,260, 6,360 and 6,000 tokens per watt-hour.
- **LLM work draws far more than the CPU and GPU watts show.** During generation the GPU read 20 W and the whole laptop 64 W. A compute-only GPU load at the same GPU watts drew 37 W. The difference follows how much memory the model streams, and no sensor covers it. `spark load gpumem`, a GPU load that only copies memory, shows the same. [Why System draw is higher than CPU and GPU watts](docs/FAQ.md#why-is-system-draw-much-higher-than-cpu-and-gpu-watts-together)
- **Light use** means no load test running, with one core kept busy by a background sync service. The runtimes are the 79.6 Wh battery divided by that draw, not a rundown test.
- **Not measured:** the same comparison on AC, where the firmware's limits are much higher.

One run per profile on the HP OmniBook X 14-ks, so treat single numbers as about ±10 %. [Full table and test conditions](docs/RESEARCH.md#profiles-on-battery-2026-12-13) · [Redraw the charts](tools/readme_charts.py)

## Install

1. Open the [latest release](https://github.com/SuperDistance/SparkHelper/releases/latest) and download `SparkHelper-<version>-win-arm64.zip` under **Assets**. This ZIP includes the .NET runtime. The smaller `-win-arm64-fx.zip` requires the **Windows Arm64 .NET 10 Desktop Runtime**. [Microsoft .NET downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
2. If you downloaded `SHA256SUMS.txt`, compare its entry for your ZIP with the output of `Get-FileHash .\SparkHelper-*-win-arm64*.zip -Algorithm SHA256` in PowerShell from the download folder.
3. Extract the entire ZIP to a folder you can keep, such as `%LOCALAPPDATA%\Programs\SparkHelper`. Open `SparkHelper.exe` from the extracted folder. Keep `spark.exe` next to it for the CLI and optional tuning helper.
4. The first time, Windows may show **Windows protected your PC**, because the executables are not code-signed. If the checksum matched, choose **More info → Run anyway**.

If you already have a release ZIP, start with the checksum or extraction step. This README describes the current checkout. For an older download, use the docs at its matching Git tag. If Releases has no published archive, [build from source](#build-from-source).

## First launch

1. The main window opens and SparkHelper saves your current Windows power settings for **Restore Windows defaults**. Efficient is the initial selection. Click a profile card to apply it. The line below the cards shows the result. Open **Details** to see which settings applied, are queued, or need attention.
2. On the HP OmniBook X 14-ks, **Auto-switch** starts enabled, with **Efficient** assigned to AC and **Battery Saver** assigned to battery. On any other laptop it starts off and the profiles carry no clock caps, so nothing changes on unplug until you turn it on. Selecting a profile remembers it for your current power source. Battery switching waits for the laptop to stay unplugged for about 45 seconds.
3. For profile GPU caps and firmware fan modes, open **Tuning & settings… → GPU → Install helper**. This optional step asks for administrator approval and installs a scheduled task that can apply tuning on profile selection, logon, resume and power-source changes. [Tuning helper permissions](SECURITY.md)
4. Close the window with **×** or Esc to leave SparkHelper running in the notification area. Enable **Tuning & settings… → System → Start with Windows** to start it in the tray at sign-in.

### Tray icon and floating monitor

| What you want to do | How |
|---|---|
| Bring the dashboard forward | Left-click the SparkHelper tray icon to open or restore the dashboard where you left it. Close it with **×** to hide it in the tray. |
| Keep the dashboard visible over another app | Turn on **Always on top** in the dashboard header. Turn it off to return to normal window stacking. SparkHelper remembers your choice. |
| Monitor watts in a smaller window | Turn on **Hover ball**. Click the ball to open the dashboard, or drag it to move it. Right-click to choose a profile, change the readings under **Show**, or **Hide ball**. The ring shows the SoC temperature in the active profile's colour. |
| Quit SparkHelper | Right-click the tray icon and choose **Exit**. This restores captured Windows power settings and keeps your profile selection for the next launch. |

## What each profile sets

| Profile | Windows power mode | CPU energy preference (AC / battery) | CPU clock cap (AC / battery) | GPU cap | Windows cooling |
|---|---|---|---|---|---|
| Performance | Best performance | 0 / 10 | Uncapped | Uncapped | Active |
| Efficient | Best performance | 25 / 40 | 3000 / 2600 MHz | 1500 MHz | Active |
| Battery Saver | Best efficiency | 80 / 100 | 2000 / 1800 MHz | 900 MHz | Passive |

These are the profiles on the HP OmniBook X 14-ks, where the caps were measured. Other laptops start with the same three profiles without CPU or GPU clock caps (Efficient uses the Balanced power mode there); set your own in **Tuning & settings…**. Lower numbers for CPU energy preference favor performance. GPU caps depend on driver support and need the tuning helper or elevation. On the development HP OmniBook, the Efficient profile improved GPU work per watt in the project's AC benchmark. [Measurements and test conditions](docs/RESEARCH.md#tuning-power-limit-undervolt-tdp-driver-62124-2026-11-21)

## Features

- **Your own profiles.** `spark settings new NAME` copies a profile under a new name and `spark settings set --profile NAME` tunes it. The tray and hover-ball menus list every profile; the dashboard's cards show the first three. [Custom profiles](docs/CLI.md#json-settings-for-automation)
- **Live sensors and logging.** The dashboard graphs GPU watts, SoC temperature, CPU utilization and system draw when available. CPU watts depend on a readable power source. Use **Tuning & settings… → System → Log sensors to CSV** to record the available measurements, including NPU watts, in `%APPDATA%\SparkHelper\logs`.
- **Unified memory planner.** Open **Plan split…** to see the GPU allocation a workload needs, compare it with the current split and check for a pending restart. The recommendation is sized for the workload and the installed memory (games: 16 GB of 32, 24 GB of 64, 32 GB of 128), not for what is set now. Apply an allocation change in the NVIDIA app. [Unified memory FAQ](docs/FAQ.md#why-doesnt-it-change-the-ramvram-split-itself)
- **Cooling and sustained performance.** Firmware fan modes are available where a built-in provider knows the laptop: validated on the HP OmniBook X 14-ks, experimental and opt-in on other HP models. Open **Sustained performance…** from the tray menu to inspect power history and the likely bottleneck, export diagnostics, or compare saved benchmark runs. Its **Load test** runs every CPU core, the GPU, or both at full load for a set time, so you can see what cooling and a tuning change do under the same load. **Monitor only** is the default. The experimental controller requires validated firmware and explicit approval. [Fan modes](docs/FAN.md) · [Sustained performance](docs/SUSTAINED.md)
- **CPU and GPU tuning.** **Tuning & settings…** exposes Windows CPU controls and a GPU clock cap. A cap limits the maximum clock speed. **Sustained performance… → GPU voltage report…** shows the voltage and frequency data the driver exposes. [GPU voltage capabilities](docs/UNDERVOLT.md)
- **Alerts and notices.** **On-screen notices** briefly displays the selected profile after a switch. **Driver stall alerts** reports display stalls recorded by Windows. Use `spark events` to inspect their history. [Display-stall FAQ](docs/FAQ.md#the-screen-freezes--goes-black-for-a-moment)
- **Battery and display.** Check battery health and estimated runtime, use **Lid: keep on** for closed-lid workloads, and set the optional 60 Hz refresh rate in Battery Saver. Battery Boost uses the NVIDIA app integration. Press **Ctrl+Alt+Shift+P** to cycle power profiles.

## Command line

Open PowerShell in the extracted folder and run:

```powershell
.\spark.exe --version
.\spark.exe --help
.\spark.exe status
.\spark.exe probe
.\spark.exe tune
```

Use `probe` and `tune` for a device report. The CLI also supports live monitoring, power and performance tests, and JSON settings for scripts. [CLI examples and settings reference](docs/CLI.md)

## Restore, update or remove

- **Restore:** Click **Restore Windows defaults** in the main window or the tray menu and confirm, to restore the captured Windows power settings and suspend profile switching until you select a profile again. With the tuning helper installed, SparkHelper queues a GPU clock reset and returns the firmware thermal preset to its default (Adaptive on HP), where SparkHelper is allowed to set it. Use `spark service status` from the CLI to check the helper's results.
- **Update:** SparkHelper asks GitHub for the latest release when it starts and once a day. When a newer one exists, an **Update** button with the version number appears on the dashboard and the tray menu shows **Update to …**. Either opens the update window with the installed and the new version and the release notes. Click **Update to …** there to confirm: SparkHelper downloads the ZIP from this repository's releases, checks its SHA-256 checksum, replaces its own files and restarts with the same profile. Nothing is downloaded or installed before that click. To check at any time, choose **Check for updates…** in the tray menu or in **Tuning & settings…**, or run `spark update`. [Turn the automatic check off or update by hand](docs/FAQ.md#how-do-updates-work) If you use the tuning helper, the dashboard then reports that the helper is an older build: choose **Tuning & settings… → GPU → Update helper** to update its copied executable.
- **Remove:** Restore Windows defaults first, and give any queued tuning-helper work time to finish. In **Tuning & settings…**, turn off **System → Start with Windows** and select **GPU → Remove** if you installed the helper. Then choose **Exit** from the tray and delete the extracted folder. Delete `%APPDATA%\SparkHelper` if you also want to remove your preferences and logs.

## Get help

- Read the [FAQ](docs/FAQ.md) or check [what has been tested on your hardware](docs/COMPATIBILITY.md).
- Open [Issues](../../issues) on GitHub for bug reports and feature requests; the GitHub button at the top of the dashboard opens the project page. [What to include in a report](CONTRIBUTING.md#reporting-problems)
- Share diagnostics from another RTX Spark laptop. [How to submit a device report](CONTRIBUTING.md#device-reports)
- Add support for your laptop: firmware thermal presets, tuned profiles or a sustained-performance provider. [Provider guide with a worked example](docs/THERMAL-PROVIDERS.md)
- Report vulnerabilities privately. [Security policy](SECURITY.md)

## Build from source

Install the .NET 10 SDK that matches your Windows machine's architecture. Get the repository source with **Code → Download ZIP** on GitHub or use a local checkout. Run these commands from the source folder containing `SparkHelper.slnx`. The same development build and tests run on Windows x64 and Arm64. Hardware testing and the portable release ZIP target Windows Arm64. [Microsoft .NET downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

```powershell
dotnet build SparkHelper.slnx -c Release
dotnet test SparkHelper.slnx -c Release --no-build
dotnet run --project src/SparkHelper.Cli -c Release --no-build -- --help
```

On Windows Arm64, run `./build/release.ps1` to create the release ZIPs and `SHA256SUMS.txt` in `dist`. [Development workflow](CONTRIBUTING.md#development) · [Architecture](docs/ARCHITECTURE.md) · [Changelog](CHANGELOG.md)

## License

SparkHelper's project-owned code is available under the [MIT license](LICENSE). The Linux research driver `tools/linux-ec/hp_ec_ffa.c` is GPL-2.0, as marked in its source file.

SparkHelper is an independent community project inspired by G-Helper. NVIDIA and RTX are trademarks of NVIDIA Corporation. [G-Helper](https://github.com/seerge/g-helper)
