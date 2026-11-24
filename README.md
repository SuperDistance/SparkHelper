<p align="center"><img src="assets/brand/logo.svg" width="128" alt="SparkHelper logo"></p>

# SparkHelper

SparkHelper is a Windows 11 tray app for **NVIDIA RTX Spark (N1X) laptops**. Switch power profiles, see where your laptop's power goes, and plan how much unified memory to reserve for the GPU. It runs natively on Arm64 and uses Windows and NVIDIA interfaces, with optional HP firmware controls.

Tested on the HP OmniBook X 14-ks000 (128 GB). Available features depend on your laptop, its firmware and its NVIDIA driver. [Compatibility and verified features](docs/COMPATIBILITY.md)

[Install](#install) · [First launch](#first-launch) · [CLI](docs/CLI.md) · [Get help](#get-help) · [Build from source](#build-from-source)

## Install

1. Open [Releases](../../releases) on the project's GitHub page and download `SparkHelper-<version>-win-arm64.zip` under **Assets**. This ZIP includes the .NET runtime. The smaller `-win-arm64-fx.zip` requires the **Windows Arm64 .NET 10 Desktop Runtime**. [Microsoft .NET downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
2. If you downloaded `SHA256SUMS.txt`, compare its entry for your ZIP with the output of `Get-FileHash .\SparkHelper-*-win-arm64*.zip -Algorithm SHA256` in PowerShell from the download folder.
3. Extract the entire ZIP to a folder you can keep, such as `%LOCALAPPDATA%\Programs\SparkHelper`. Open `SparkHelper.exe` from the extracted folder. Keep `spark.exe` next to it for the CLI and optional tuning helper.

If you already have a release ZIP, start with the checksum or extraction step. This README describes the current checkout. For an older download, use the docs at its matching Git tag. If Releases has no published archive, [build from source](#build-from-source).

![SparkHelper main window with profile cards, live sensors and a unified-memory planner](docs/images/screenshot.png)

## First launch

1. The main window opens and SparkHelper saves your current Windows power settings for **Restore Windows defaults**. Efficient is the initial selection. Click a profile card to apply it, and check the status line for any settings that were skipped or failed.
2. **Auto-switch** starts enabled, with **Efficient** assigned to AC and **Battery Saver** assigned to battery. Selecting a profile remembers it for your current power source. Battery switching waits for the laptop to stay unplugged for about 45 seconds.
3. For profile GPU caps and supported HP firmware fan modes, open **Tuning & settings… → GPU → Install helper**. This optional step asks for administrator approval and installs a scheduled task that can apply tuning on profile selection, logon, resume and power-source changes. [Tuning helper permissions](SECURITY.md)
4. Close the window to keep SparkHelper in the notification area. Open **Tuning & settings… → System → Start with Windows** if you want the tray app to open at sign-in. Right-click the tray icon for profiles, the hover ball, **Sustained performance…** and **Exit**.

## Profiles

| Profile | Windows power mode | CPU energy preference (AC / battery) | CPU clock cap (AC / battery) | GPU cap | Windows cooling |
|---|---|---|---|---|---|
| Performance | Best performance | 0 / 10 | Uncapped | Uncapped | Active |
| Efficient | Best performance | 25 / 40 | 3000 / 2600 MHz | 1500 MHz | Active |
| Battery Saver | Best efficiency | 80 / 100 | 2000 / 1800 MHz | 900 MHz | Passive |

Lower numbers for CPU energy preference favor performance. GPU caps depend on driver support and need the tuning helper or elevation. On the development HP OmniBook, the Efficient profile improved GPU work per watt in the project's AC benchmark. [Measurements and test conditions](docs/RESEARCH.md#tuning-power-limit-undervolt-tdp-driver-62124-2026-11-21)

## Features

- **Live sensors and hover ball.** See the CPU, GPU, NPU, SoC and battery readings your machine exposes. Click the ball to cycle profiles, drag to reposition, double-click to open the window, or right-click and choose **Show** to pick its readings. Use **Tuning & settings… → System → Log sensors to CSV** to record readings.
- **Unified memory planner.** Open **Plan split…** to estimate the GPU allocation a workload needs, inspect the current split and check for a pending restart. Apply an allocation change in the NVIDIA app. [Unified memory FAQ](docs/FAQ.md#why-doesnt-it-change-the-ramvram-split-itself)
- **Cooling and sustained performance.** Compatible HP firmware exposes preset fan tables. The sustained-performance window monitors long GPU workloads by default. Its experimental controller requires verified firmware and explicit approval. [Fan modes](docs/FAN.md) · [Sustained performance](docs/SUSTAINED.md)
- **GPU tuning and diagnostics.** GPU clock caps can improve efficiency. Use `spark tune` or `spark undervolt probe` to see what the driver exposes, and `spark events` to look up display stalls. [GPU voltage capabilities](docs/UNDERVOLT.md) · [Display-stall FAQ](docs/FAQ.md#the-screen-freezes--goes-black-for-a-moment)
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

- **Restore:** Click **Restore Windows defaults** in the main window to restore the captured Windows power settings and suspend profile switching until you select a profile again. With the tuning helper installed, SparkHelper queues a GPU clock reset and returns supported HP firmware to Adaptive. Use `spark service status` from the CLI to check the helper's results.
- **Update:** Choose **Exit** from the tray, replace the extracted files with the new ZIP contents, then open `SparkHelper.exe`. If you use the tuning helper, choose **Install helper** again to update its copied executable.
- **Remove:** Restore Windows defaults first, and give any queued tuning-helper work time to finish. In **Tuning & settings…**, turn off **System → Start with Windows** and select **GPU → Remove** if you installed the helper. Then choose **Exit** from the tray and delete the extracted folder. Delete `%APPDATA%\SparkHelper` if you also want to remove your preferences and logs.

## Get help

- Read the [FAQ](docs/FAQ.md) or check [what has been tested on your hardware](docs/COMPATIBILITY.md).
- Open [Issues](../../issues) on GitHub for bug reports and feature requests. [What to include in a report](CONTRIBUTING.md#reporting-problems)
- Share diagnostics from another RTX Spark laptop. [How to submit a device report](CONTRIBUTING.md#device-reports)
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
