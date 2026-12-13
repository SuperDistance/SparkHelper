<p align="center"><img src="assets/brand/logo.svg" width="128" alt="SparkHelper logo"></p>

# SparkHelper

SparkHelper is a Windows 11 tray app for **NVIDIA RTX Spark (N1X) laptops**. Switch power profiles, see where your laptop's power goes, and plan how much unified memory to reserve for the GPU. It runs natively on Arm64 and uses Windows and NVIDIA interfaces, with optional HP firmware controls.

Developed and measured on one laptop, the HP OmniBook X 14-ks000 (128 GB). Features that use only Windows and the NVIDIA driver run on any RTX Spark laptop. Anything tied to one model or firmware is off, or opt-in and labelled experimental, everywhere else. [What runs where](docs/COMPATIBILITY.md)

> **Use at your own risk.** SparkHelper changes Windows power settings and GPU clock limits, and on supported HP firmware it sends the same undocumented thermal-profile command HP's own software uses. It is not made, tested or endorsed by HP or NVIDIA, and it comes with no warranty ([MIT license](LICENSE)). Every change can be undone with **Restore Windows defaults**. Firmware and GPU clock writes happen only through the tuning helper you install with administrator approval, or from an elevated command. The sustained-performance controller stays monitor-only until you approve it on validated firmware.

[Install](#install) · [First launch](#first-launch) · [CLI](docs/CLI.md) · [Get help](#get-help) · [Build from source](#build-from-source)

## Install

1. Open [Releases](../../releases) on the project's GitHub page and download `SparkHelper-<version>-win-arm64.zip` under **Assets**. This ZIP includes the .NET runtime. The smaller `-win-arm64-fx.zip` requires the **Windows Arm64 .NET 10 Desktop Runtime**. [Microsoft .NET downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
2. If you downloaded `SHA256SUMS.txt`, compare its entry for your ZIP with the output of `Get-FileHash .\SparkHelper-*-win-arm64*.zip -Algorithm SHA256` in PowerShell from the download folder.
3. Extract the entire ZIP to a folder you can keep, such as `%LOCALAPPDATA%\Programs\SparkHelper`. Open `SparkHelper.exe` from the extracted folder. Keep `spark.exe` next to it for the CLI and optional tuning helper.

If you already have a release ZIP, start with the checksum or extraction step. This README describes the current checkout. For an older download, use the docs at its matching Git tag. If Releases has no published archive, [build from source](#build-from-source).

<a href="docs/images/screenshot.png"><img src="docs/images/screenshot.png" width="465" alt="SparkHelper dashboard showing the Always on top switch, three power profiles, live readings, and unified memory."></a>

*The dashboard on an HP OmniBook X 14. Use **Always on top** to watch it alongside a workload. The battery tile shows charge when plugged in and switches to **System draw** when the discharging battery reports watts. The **Sustained performance** row shows what the sustained-performance controller is doing and opens its window. Hover over a profile card to see what it sets, and over a tile, toggle or setting for an explanation. Ctrl+1 to Ctrl+3 apply the profiles.*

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

## Profiles

| Profile | Windows power mode | CPU energy preference (AC / battery) | CPU clock cap (AC / battery) | GPU cap | Windows cooling |
|---|---|---|---|---|---|
| Performance | Best performance | 0 / 10 | Uncapped | Uncapped | Active |
| Efficient | Best performance | 25 / 40 | 3000 / 2600 MHz | 1500 MHz | Active |
| Battery Saver | Best efficiency | 80 / 100 | 2000 / 1800 MHz | 900 MHz | Passive |

These are the profiles on the HP OmniBook X 14-ks, where the caps were measured. Other laptops start with the same three profiles without CPU or GPU clock caps (Efficient uses the Balanced power mode there); set your own in **Tuning & settings…**. Lower numbers for CPU energy preference favor performance. GPU caps depend on driver support and need the tuning helper or elevation. On the development HP OmniBook, the Efficient profile improved GPU work per watt in the project's AC benchmark. [Measurements and test conditions](docs/RESEARCH.md#tuning-power-limit-undervolt-tdp-driver-62124-2026-11-21)

What the profiles did on battery on that laptop (one run each, 2026-12-13):

| On battery | Performance | Efficient | Battery Saver |
|---|---|---|---|
| System draw with a light background load | 35 to 44 W | 15 to 20 W | 10 to 11 W |
| All CPU cores busy: speed, system draw | 100 %, 40 W | 102 %, 39 W | 56 %, 17 W |
| One CPU core busy: speed | 100 % | 95 % | 39 % |
| GPU busy: speed, system draw | 100 %, 36 W | 104 %, 36 W | 63 %, 23 W |
| Local LLM text generation (GPU) | 112 tokens/s | 114 tokens/s | 76 tokens/s |

On battery the firmware holds the CPU near 22 W and the GPU near 20 W in every profile, so Efficient is as fast as Performance under a full load and saves its power at light load, where Performance keeps the cores at top clocks. Battery Saver has the lowest draw in every row and is much slower for single-threaded work. [How this was measured](docs/RESEARCH.md#profiles-on-battery-2026-12-13)

## Features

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
- **Update:** Choose **Exit** from the tray, replace the extracted files with the new ZIP contents, then open `SparkHelper.exe`. If you use the tuning helper, the dashboard then reports that the helper is an older build: choose **Tuning & settings… → GPU → Update helper** to update its copied executable.
- **Remove:** Restore Windows defaults first, and give any queued tuning-helper work time to finish. In **Tuning & settings…**, turn off **System → Start with Windows** and select **GPU → Remove** if you installed the helper. Then choose **Exit** from the tray and delete the extracted folder. Delete `%APPDATA%\SparkHelper` if you also want to remove your preferences and logs.

## Get help

- Read the [FAQ](docs/FAQ.md) or check [what has been tested on your hardware](docs/COMPATIBILITY.md).
- Open [Issues](../../issues) on GitHub for bug reports and feature requests. [What to include in a report](CONTRIBUTING.md#reporting-problems)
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
