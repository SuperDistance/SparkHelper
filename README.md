<p align="center"><img src="assets/brand/logo.svg" width="112" alt="SparkHelper logo"></p>

<h1 align="center">SparkHelper</h1>

<p align="center">
  <b>Turn your RTX Spark laptop into a 24/7 local AI node, and make a charge last up to 3× longer.</b><br>
  Plugged in, sustained performance overrides the firmware's power throttling. On battery, three profiles that switch themselves cut light-use draw from 31 W to 10 W.<br>
  What G-Helper is to ASUS and ROG laptops, for NVIDIA N1X laptops on Windows on Arm: one small tray app, no driver, no Windows service.
</p>

<p align="center">
  <a href="https://github.com/SuperDistance/SparkHelper/actions/workflows/ci.yml"><img src="https://github.com/SuperDistance/SparkHelper/actions/workflows/ci.yml/badge.svg" alt="CI status"></a>
  <a href="https://github.com/SuperDistance/SparkHelper/releases/latest"><img src="https://img.shields.io/github/v/release/SuperDistance/SparkHelper?label=release&color=2ea44f" alt="Latest release"></a>
  <img src="https://img.shields.io/badge/Windows%2011-Arm64-0078D4" alt="Windows 11 on Arm64">
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-2ea44f" alt="MIT license"></a>
</p>

<p align="center">
  <b><a href="https://github.com/SuperDistance/SparkHelper/releases/latest">⬇ Download for Windows Arm64</a></b> ·
  <a href="#get-started">Get started</a> · <a href="#sustained-performance">Sustained performance</a> · <a href="#three-profiles">Profiles</a> · <a href="#how-it-works">How it works</a> · <a href="#contribute">Contribute</a> · <a href="docs/CLI.md">CLI</a> · <a href="docs/FAQ.md">FAQ</a>
</p>

<p align="center">
  <a href="docs/images/screenshot.png"><img src="docs/images/screenshot.png" width="465" alt="SparkHelper dashboard showing the GitHub button, the Always on top switch, three power profiles, live readings, sustained performance on and armed, and unified memory."></a>
</p>

- **Full power for as long as the job runs.** The OmniBook's firmware halves the GPU's power eight minutes into a load, from 57 W to 28 W. With sustained performance it held about 49 W, and throughput went from 49 to 65–81 TFLOPS, 33 to 65 % more.
- **Longer on battery at the same speed.** Efficient was as fast as Performance under every full load we tested and drew 16 W instead of 31 W in light use. Battery Saver goes down to 10 W: an estimated 7.9 hours instead of 2.6.
- **Made for long unattended runs.** Guards against the two blue screens that hit this chip during long GPU jobs (`0x19C` on screen wake, `0x14F` on standby), alerts for display-driver stalls and for a GPU stuck at its lowest clock, and a switch that moves OneDrive to Efficiency mode, which took about 15 W off the CPU cores here.
- **Every watt on screen.** CPU, GPU and whole-laptop draw, SoC temperature and the limit that holds the GPU back, in the dashboard, a floating ball or `spark.exe`.

**The goal** is a G-Helper for RTX Spark: one native Windows on Arm tray app that manages the laptop without the maker's software stack. Power (TDP) limits and undervolting will be added once NVIDIA's driver supports them; SparkHelper already checks for both and shows what the driver exposes.

Developed and measured on the HP OmniBook X 14-ks000. Profiles and sensors run on any RTX Spark laptop. Sustained performance and fan modes need a provider for the laptop, and the OmniBook is the only one so far. [What runs where](docs/COMPATIBILITY.md) · [Add your laptop](#contribute)

## Sustained performance

A laptop that serves a model all day spends its time in the state the maker tuned for a few minutes of load.

On the OmniBook X 14 the chip gets its full budget after a thermal-profile write: about 60 W across the CPU, GPU and NPU rails. Two minutes later the firmware starts to lower it, and after eight minutes the rails are at about 30 W while the chip cools down. It is a power policy, not heat, and it happens on stock Windows and on Linux.

Sending HP's own thermal-profile command again restarts the full budget. SparkHelper watches for the decline while the GPU is loaded and re-sends the command, paced and under temperature guards.

| On AC, after the first 10 minutes of a load | Without | With sustained performance |
|---|---|---|
| GPU power, fp16 matrix benchmark, 20 to 25 minute runs | 28.7 W | about 49 W (53 W with the guard at 95 °C) |
| Throughput in the same runs | 49 TFLOPS | 65 to 81 TFLOPS |
| GPU power over three weeks of daily use, LLM serving and benchmarks | 24 W median | 42 W median |

<a href="docs/images/sustained.png"><img src="docs/images/sustained.png" width="760" alt="Sustained performance window in Experimental mode: automatic firmware writes are on and armed, with live readings, recovery activity, the load test buttons and a 30-minute history of GPU and CPU watts."></a>

<sub>The screenshot shows the SoC guard raised to 95 °C; the default pauses re-sends at 92 °C.</sub>

- **LLM engine.** Every LLM number here was measured with [Basalt](https://github.com/SuperDistance/basalt-rtx-spark), the inference engine for RTX Spark laptops developed on the same machine. Its benchmark notes put the cost of the firmware's floor at 20 to 40 % of the later phases of a run. [Basalt: the power state matters](https://github.com/SuperDistance/basalt-rtx-spark/blob/main/benchmarks/README.md#the-power-state-matters)
- **Where this came from.** The decline and its reset were worked out on Linux in [NVIDIA/open-gpu-kernel-modules issue 1521](https://github.com/NVIDIA/open-gpu-kernel-modules/issues/1521), opened by seankd3, with the measurements by lozzamatron and kk1987. SparkHelper reproduced it on Windows and sends the command through HP's own WMI interface. [Full write-up](docs/SUSTAINED.md)
- **Turn it on.** Install the tuning helper, click the **Sustained performance** row on the dashboard and choose **Experimental**. It starts as a dry run that only logs. **Approve…** and switch **Dry run** off to let it write; **Emergency stop** returns it to monitoring.

> [!WARNING]
> **Experimental, and it can put your laptop at risk.** Holding the full budget keeps the chip in the high 80s and low 90s °C and the fans loud for as long as the load runs, and it relies on an undocumented firmware command. The guards lower the risk and do not remove it: SoC temperature (re-sends pause at 92 °C), battery temperature (45 °C), AC only, a limit on writes per hour, a check after every re-send and an emergency stop. What weeks of this do to a battery or a mainboard is not known. Use the laptop's own charger: under this load a 100 W charger runs at its limit. It is off until you approve it, and it exists only where a provider was validated for the exact model and firmware: today the HP OmniBook X 14-ks, board 8F22, BIOS F.06.

## Three profiles

**On battery, pick Efficient.** It was as fast as Performance under every full load we tested, at about half the draw in light use.

| You want | Profile | Measured on battery |
|---|---|---|
| Full speed while plugged in | Performance | No caps, maximum boost. 31 W in light use: an estimated 2.6 hours. |
| The same speed for less power | **Efficient** | 100 to 106 % of Performance under full CPU, GPU and LLM loads. 16 W in light use: an estimated 4.9 hours. |
| The longest runtime | Battery Saver | 10 W in light use: an estimated 7.9 hours. 56 to 75 % of the speed under load. |

**Auto-switch** gives AC and battery a profile each and applies it when you plug in or unplug. That sets more than the Windows power mode does: CPU and GPU clock caps and the cooling policy change with it.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/chart-speed-dark.svg">
  <img src="docs/images/chart-speed-light.svg" width="760" alt="Bar chart of speed by profile on battery. All CPU cores: 624, 636 and 352 million iterations per second for Performance, Efficient and Battery Saver. One CPU core: 100, 95 and 39 percent. GPU compute: 66, 69 and 42 billion iterations per second. LLM prompt read: 1,812, 1,921 and 1,359 tokens per second. LLM generation: 112, 114 and 76 tokens per second.">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/chart-draw-dark.svg">
  <img src="docs/images/chart-draw-light.svg" width="760" alt="Bar chart of system draw by profile on battery. Light use: 31, 16 and 10 watts for Performance, Efficient and Battery Saver. All CPU cores busy: 40, 39 and 17 watts. GPU busy: 36, 36 and 23 watts. CPU and GPU busy: 48, 48 and 31 watts. LLM generation: 64, 64 and 46 watts.">
</picture>

One run per profile, so treat single numbers as about ±10 %. Runtimes are the 79.6 Wh battery divided by the draw. [Full table and test conditions](docs/RESEARCH.md#profiles-on-battery-2026-12-13) · [Why LLM work draws more than the GPU watts show](docs/FAQ.md#why-is-system-draw-much-higher-than-cpu-and-gpu-watts-together)

<details>
<summary>What each profile sets</summary>

| Profile | Windows power mode | CPU energy preference (AC / battery) | CPU clock cap (AC / battery) | GPU cap | Windows cooling |
|---|---|---|---|---|---|
| Performance | Best performance | 0 / 10 | Uncapped | Uncapped | Active |
| Efficient | Best performance | 25 / 40 | 3000 / 2600 MHz | 1500 MHz | Active |
| Battery Saver | Best efficiency | 80 / 100 | 2000 / 1800 MHz | 900 MHz | Passive |

These caps were measured on the OmniBook. Other laptops start with the same three profiles without clock caps. In **Tuning & settings…**, the GPU clock cap, the cooling policy and the firmware preset are saved to the current profile; the CPU sliders and frequency cap apply at once and last until the next profile switch. To keep a CPU setting in a profile use `spark settings set --profile NAME`, and add profiles with `spark settings new NAME`.

</details>

## How it works

The N1X cannot be undervolted, and neither the NVIDIA driver nor Windows offers a power or TDP limit for it, so the maker's firmware and cooling decide how the laptop runs. SparkHelper uses the three interfaces that are left. [What we checked](docs/POWER-BUDGET.md#2-there-is-no-native-limit)

- **Windows** for the profiles: power mode, CPU clock cap and energy preference, boost and cooling policy. No administrator rights needed.
- **The NVIDIA driver** for the GPU: watts, clocks, temperatures, the reason it is being held back, and the GPU clock cap.
- **The laptop's firmware** for fan modes and sustained performance, through a provider written for that laptop. On the OmniBook this is the same thermal-profile command HP's own software sends.

GPU clock caps and firmware writes need administrator rights. An optional tuning helper, a scheduled task you approve once, does only those. **Restore Windows defaults** undoes everything.

[G-Helper](https://github.com/seerge/g-helper) can set power limits and fan curves because ASUS laptops expose them. The N1X has no power limit to set and the OmniBook no fan curve, so SparkHelper works with clock caps, firmware modes and sustained performance.

<a id="install"></a>

## Get started

1. **Download** `SparkHelper-<version>-win-arm64.zip` from the [latest release](https://github.com/SuperDistance/SparkHelper/releases/latest) and extract it to a folder you keep.
2. **Open `SparkHelper.exe`.** It is not code-signed, so Windows may show **Windows protected your PC**: choose **More info → Run anyway**.
3. **Pick a profile.** A short welcome shows the rest.

For GPU clock caps, fan modes and sustained performance, install the tuning helper under **Tuning & settings… → GPU**. [What the helper installs](SECURITY.md) The release page also has `SHA256SUMS.txt` to check the download, and a smaller `-fx.zip` that needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).

## Tuning & settings

Every CPU, GPU, cooling and system option is in one window, and each has an **ⓘ** that says what it does.

<a href="docs/images/settings.png"><img src="docs/images/settings.png" width="760" alt="The Tuning and settings window: CPU sliders for maximum processor state and energy preference, boost policy and frequency cap; GPU clock cap and tuning helper; refresh rate, Windows cooling policy and firmware thermal preset; system switches. Every option has a small information icon."></a>

## Also included

- **Unified memory planner:** how much memory to reserve for the GPU for a game or a local model. [Why it does not change the split itself](docs/FAQ.md#why-doesnt-it-change-the-ramvram-split-itself)
- **Load test:** every CPU core, the GPU, or both at full load, to compare cooling and tuning. [Load test](docs/SUSTAINED.md#load-test)
- **Hover ball and Always on top**, to watch a workload from a corner of the screen.
- **Command line:** `spark.exe` switches profiles, tunes, diagnoses and runs load tests from a terminal, with JSON output for `settings`, `update` and `undervolt probe`. [CLI reference](docs/CLI.md)
- **Crash guards for GPU jobs:** **Screen on: GPU busy** and **No sleep: GPU busy** keep Windows from the screen-wake and standby transitions that crashed this chip under load. [0x19C](docs/FAQ.md#the-laptop-crashed-blue-screen-0x19c-after-waking-the-screen-during-a-long-gpu-job) · [0x14F](docs/FAQ.md#the-laptop-froze-and-rebooted-0x14f-after-pressing-the-power-button-during-a-gpu-job)
- **Efficiency mode for background apps:** one switch for OneDrive, `spark efficiency add NAME` for others. [Details](docs/FAQ.md#onedrive-or-another-background-app-keeps-the-cpu-busy)
- **Firmware fan modes**, CSV logging, battery health, **Lid: keep on**, and alerts for display stalls. [Fan modes](docs/FAN.md)
- **Updates from inside the app**, checked against the release's SHA-256. [How updates work](docs/FAQ.md#how-do-updates-work)

## Contribute

SparkHelper knows one laptop well. Everything tied to a maker's firmware is a provider: one or two small classes and a line in a registry, with a worked example that is compiled and tested on every build.

- **Add your laptop:** firmware thermal presets, tuned profile caps, or a sustained-performance provider. [Provider guide](docs/THERMAL-PROVIDERS.md)
- **Share your data:** profile comparisons, power logs, and runs with and without sustained performance, including LLM runs. [What to send](CONTRIBUTING.md#share-your-measurements)
- **Send a device report:** three commands tell us what your laptop exposes. [Device reports](CONTRIBUTING.md#device-reports)
- **Report a problem** in [Issues](https://github.com/SuperDistance/SparkHelper/issues). Vulnerabilities go through the [security policy](SECURITY.md).

## Restore, update, remove

- **Restore:** **Restore Windows defaults** puts back the power settings Windows had, removes the GPU clock cap and returns the firmware preset to its default.
- **Update:** the **Update** button or **Check for updates…** in the tray menu downloads, checks and installs; `spark update` only checks. Then renew the helper under **Tuning & settings… → GPU → Update helper**.
- **Remove:** restore, remove the helper, turn off **Start with Windows**, choose **Exit** from the tray and delete the folder. `%APPDATA%\SparkHelper` holds preferences and logs.

## Documentation

[Compatibility](docs/COMPATIBILITY.md) · [Sustained performance](docs/SUSTAINED.md) · [Fan modes](docs/FAN.md) · [CLI](docs/CLI.md) · [FAQ](docs/FAQ.md) · [Adding a laptop](docs/THERMAL-PROVIDERS.md) · [Architecture](docs/ARCHITECTURE.md) · [Research and measurements](docs/RESEARCH.md) · [Undervolting](docs/UNDERVOLT.md) · [Power budget (design only)](docs/POWER-BUDGET.md) · [Security](SECURITY.md) · [Changelog](CHANGELOG.md)

## Build from source

```powershell
dotnet build SparkHelper.slnx -c Release
dotnet test SparkHelper.slnx -c Release --no-build
```

Needs the .NET 10 SDK; builds and tests run on Windows x64 and Arm64. [Development workflow](CONTRIBUTING.md#development) · [Architecture](docs/ARCHITECTURE.md) · [Changelog](CHANGELOG.md)

## License

MIT for the project's own code. [License](LICENSE) The Linux research driver `tools/linux-ec/hp_ec_ffa.c` is GPL-2.0, as marked in its source file.

SparkHelper is an independent community project inspired by [G-Helper](https://github.com/seerge/g-helper). It is not made or endorsed by HP or NVIDIA and comes with no warranty. NVIDIA and RTX are trademarks of NVIDIA Corporation.
