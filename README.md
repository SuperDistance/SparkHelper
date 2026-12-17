<p align="center"><img src="assets/brand/logo.svg" width="112" alt="SparkHelper logo"></p>

<h1 align="center">SparkHelper</h1>

<p align="center">
  <b>Power profiles, live watts and sustained performance for NVIDIA RTX Spark (N1X) laptops.</b><br>
  A native Windows on Arm tray app and command line, inspired by G-Helper.
</p>

<p align="center">
  SparkHelper is to RTX Spark laptops what G-Helper is to ASUS and ROG laptops: one small tray app instead of a stack of vendor software.<br>
  It installs no driver and no Windows service. It only uses interfaces that are already on the laptop.
</p>

<p align="center">
  <a href="../../actions/workflows/ci.yml"><img src="https://github.com/SuperDistance/SparkHelper/actions/workflows/ci.yml/badge.svg" alt="CI status"></a>
  <img src="https://img.shields.io/badge/Windows%2011-Arm64-0078D4" alt="Windows 11 on Arm64">
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-2ea44f" alt="MIT license"></a>
</p>

<p align="center">
  <b><a href="https://github.com/SuperDistance/SparkHelper/releases/latest">⬇ Download for Windows Arm64</a></b> ·
  <a href="#get-started">Get started</a> · <a href="#how-it-works">How it works</a> · <a href="#three-profiles">Profiles</a> · <a href="#sustained-performance">Sustained performance</a> · <a href="#contribute">Contribute</a> · <a href="docs/CLI.md">CLI</a> · <a href="docs/FAQ.md">FAQ</a>
</p>

<p align="center">
  <a href="docs/images/screenshot.png"><img src="docs/images/screenshot.png" width="465" alt="SparkHelper dashboard showing the GitHub button, the Always on top switch, three power profiles, live readings, sustained performance on and armed, and unified memory."></a>
</p>

## Why SparkHelper exists

The N1X cannot be undervolted, and neither the NVIDIA driver nor Windows offers a power or TDP limit for it. How fast, how hot and how long an RTX Spark laptop runs is decided by the maker's firmware and cooling. SparkHelper works with the controls that remain. [What we checked](docs/POWER-BUDGET.md#2-there-is-no-native-limit)

- **See where the watts go.** CPU, GPU and whole-laptop draw, SoC temperature and the limit that holds the GPU back, in the dashboard, a small floating ball or `spark.exe`.
- **Three profiles that switch by themselves.** Performance, Efficient and Battery Saver set the Windows power mode, CPU and GPU clock caps and cooling together, and change when you plug in or unplug. That reaches further than the Windows power mode alone: in light use on battery, Battery Saver drew 10 W where Performance drew 31 W.
- **Sustained performance.** Some firmware gives the chip its full power for a few minutes and then halves it, whatever the temperature. On a supported laptop, SparkHelper keeps it near the full budget for as long as the load runs.

Developed and measured on one laptop, the HP OmniBook X 14-ks000 (128 GB). Profiles, sensors and the memory planner use only Windows and the NVIDIA driver, so they run on any RTX Spark laptop. Firmware features need a provider written for the laptop, and the OmniBook is the only one so far. [What runs where](docs/COMPATIBILITY.md) · [Add your laptop](#contribute)

## How it works

[G-Helper](https://github.com/seerge/g-helper) replaces Armoury Crate by talking to the ASUS firmware directly. SparkHelper does the same job for the N1X, in three layers:

- **Windows** for the profiles: power mode, CPU clock cap and energy preference, boost and cooling policy. These work on any RTX Spark laptop and need no administrator rights.
- **The NVIDIA driver** for everything about the GPU: watts, clocks, temperatures, the reason the GPU is being held back, and the GPU clock cap.
- **The laptop's firmware** for fan modes and sustained performance, through a provider written for that laptop. On the HP OmniBook X 14 this is the same thermal-profile command HP's own software sends. Without a provider these controls stay off.

Changing the GPU clock cap or a firmware mode needs administrator rights. For that there is an optional tuning helper: a scheduled task you approve once, which does only those writes. Everything SparkHelper changes is undone by **Restore Windows defaults**.

The difference from G-Helper is what the hardware allows. ASUS laptops expose power limits and fan curves. The N1X has no power limit to set and the OmniBook exposes no fan curve, so SparkHelper works with clock caps, firmware modes and, where the firmware lowers its budget, sustained performance.

## Three profiles

**On battery, pick Efficient.** Under every full load we tested it was as fast as Performance, and in light use it drew about half the power.

| You want | Profile | Measured on battery |
|---|---|---|
| Full speed while plugged in | Performance | No caps, maximum boost. 31 W in light use: an estimated 2.6 hours from a full charge. |
| The same speed for less power | **Efficient** | 100 to 106 % of Performance under full CPU, GPU and LLM loads, 95 % on one core. 16 W in light use: an estimated 4.9 hours. |
| The longest runtime | Battery Saver | 10 W in light use: an estimated 7.9 hours. 56 to 75 % of the speed under load, 39 % on one core. |

**Auto-switch** gives AC and battery a profile each and applies it when you plug in or unplug. On the OmniBook it starts on, with Efficient on AC and Battery Saver on battery; selecting a profile remembers it for the current power source.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/chart-speed-dark.svg">
  <img src="docs/images/chart-speed-light.svg" width="760" alt="Bar chart of speed by profile on battery. All CPU cores: 624, 636 and 352 million iterations per second for Performance, Efficient and Battery Saver. One CPU core: 100, 95 and 39 percent. GPU compute: 66, 69 and 42 billion iterations per second. LLM prompt read: 1,812, 1,921 and 1,359 tokens per second. LLM generation: 112, 114 and 76 tokens per second.">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/chart-draw-dark.svg">
  <img src="docs/images/chart-draw-light.svg" width="760" alt="Bar chart of system draw by profile on battery. Light use: 31, 16 and 10 watts for Performance, Efficient and Battery Saver. All CPU cores busy: 40, 39 and 17 watts. GPU busy: 36, 36 and 23 watts. CPU and GPU busy: 48, 48 and 31 watts. LLM generation: 64, 64 and 46 watts.">
</picture>

- **Efficient costs no speed under load.** On battery the firmware holds the CPU near 22 W and the GPU near 20 W in every profile. Efficient's clock caps sit just above those limits, so they only bite in light use.
- **Battery Saver buys runtime, not cheaper GPU work.** It does 36 % more CPU work per watt-hour. GPU and LLM jobs get slower at the same cost per unit of work.
- **LLM work draws far more than the CPU and GPU watts show.** During generation the GPU read 20 W and the whole laptop 64 W. The rest follows how much memory the model streams, and no sensor covers it. [Why System draw is higher](docs/FAQ.md#why-is-system-draw-much-higher-than-cpu-and-gpu-watts-together)

One run per profile, so treat single numbers as about ±10 %. Runtimes are the 79.6 Wh battery divided by the draw, not a rundown test. The same comparison on AC is not measured yet. [Full table and test conditions](docs/RESEARCH.md#profiles-on-battery-2026-12-13) · [Redraw the charts](tools/readme_charts.py)

| Profile | Windows power mode | CPU energy preference (AC / battery) | CPU clock cap (AC / battery) | GPU cap | Windows cooling |
|---|---|---|---|---|---|
| Performance | Best performance | 0 / 10 | Uncapped | Uncapped | Active |
| Efficient | Best performance | 25 / 40 | 3000 / 2600 MHz | 1500 MHz | Active |
| Battery Saver | Best efficiency | 80 / 100 | 2000 / 1800 MHz | 900 MHz | Passive |

These caps were measured on the OmniBook. Other laptops start with the same three profiles without clock caps; set your own in **Tuning & settings…**, or add profiles with `spark settings new NAME`. GPU caps need the tuning helper.

## Sustained performance

For when the maker's power policy is more conservative than the cooling needs it to be.

**What happens on the OmniBook X 14.** After a thermal-profile write the chip gets its full budget: about 60 W across the CPU, GPU and NPU rails, with the GPU near 57 W. About two minutes later the firmware starts to lower it, and about eight minutes after the write the GPU sits near 28 W, about 30 W across the rails, while the chip cools down. This is the firmware's power policy and not heat, and it happens on stock Windows and on Linux.

**What SparkHelper does.** Sending HP's own thermal-profile command again restarts the full budget. The controller watches for the decline while the GPU is loaded and re-sends the command through the tuning helper, paced and under temperature guards. It is meant for the Performance profile: a GPU cap or a quiet fan mode that you chose is a limit it leaves alone.

| On AC, after the first 10 minutes of a load | Without | With sustained performance |
|---|---|---|
| GPU power, fp16 matrix benchmark, 20 to 25 minute runs | 28.7 W | about 49 W (53 W with the guard at 95 °C) |
| Throughput in the same runs | 49 TFLOPS | 65 to 81 TFLOPS |
| GPU power in three weeks of the laptop's own use: 51 busy stretches over 15 minutes, LLM serving and benchmarks | 24 W median (7.7 hours) | 42 W median (5.9 hours) |

<a href="docs/images/sustained.png"><img src="docs/images/sustained.png" width="760" alt="Sustained performance window in Experimental mode: automatic firmware writes are on and armed, with live readings, recovery activity, the load test buttons and a 30-minute history of GPU and CPU watts."></a>

**LLM work.** Every LLM number in this project was measured with [Basalt](https://github.com/SuperDistance/basalt-rtx-spark), the inference engine for RTX Spark laptops that is developed on the same machine. Its benchmark notes put the cost of the firmware's floor at 20 to 40 % of the later phases of a run, which is why every Basalt result states the power state it ran in. A side-by-side LLM run with and without the controller is still to be measured here. [Basalt: the power state matters](https://github.com/SuperDistance/basalt-rtx-spark/blob/main/benchmarks/README.md#the-power-state-matters)

**Where this came from.** The decline, and the fact that re-sending the thermal profile resets it, were worked out on Linux by the people in [NVIDIA/open-gpu-kernel-modules issue 1521](https://github.com/NVIDIA/open-gpu-kernel-modules/issues/1521), opened by seankd3, with the measurements by lozzamatron and kk1987. [spark-dashboard](https://github.com/zyyangzy/spark-dashboard) by zyyangzy has a Linux daemon for it. SparkHelper reproduced the decline on Windows and sends the command through HP's own WMI interface. [Full write-up](docs/SUSTAINED.md)

> **Experimental, and it can put your laptop at risk.** Holding the full budget keeps the chip in the high 80s and low 90s °C and the fans loud for as long as the load runs, and it relies on an undocumented firmware command. The guards lower the risk and do not remove it: SoC temperature (re-sends pause at 92 °C), battery temperature (45 °C), AC only, a limit on writes per hour, a check after every re-send and an emergency stop. What weeks of this do to a battery or a mainboard is not known. It is off until you approve it, and it exists only where a provider was written and validated for the exact model and firmware: today the HP OmniBook X 14-ks, board 8F22, BIOS F.06. On every other laptop it only monitors.

To turn it on: install the tuning helper (**Tuning & settings… → GPU → Install helper**), click the **Sustained performance** row on the dashboard and choose **Experimental**. It starts as a dry run that only logs what it would do. **Approve…** and switch **Dry run** off to let it write. **Emergency stop** returns it to monitoring.

<a id="install"></a>

## Get started

1. **Download** `SparkHelper-<version>-win-arm64.zip` from the [latest release](https://github.com/SuperDistance/SparkHelper/releases/latest) and extract the whole ZIP to a folder you keep, such as `%LOCALAPPDATA%\Programs\SparkHelper`.
2. **Open `SparkHelper.exe`.** The executables are not code-signed, so Windows may show **Windows protected your PC** the first time: choose **More info → Run anyway**.
3. **Pick a profile.** That is all it needs. SparkHelper first saves the Windows power settings you had, so **Restore Windows defaults** can always put them back.

<p align="center"><img src="docs/images/welcome.png" width="540" alt="The welcome dialog on first launch: pick a profile, the optional tuning helper for GPU clock caps and firmware fan modes, and closing the window keeps SparkHelper in the notification area. A checkbox starts SparkHelper with Windows and a button opens the tuning settings."></p>

When you want more:

- **GPU clock caps and firmware fan modes** need the tuning helper: **Tuning & settings… → GPU → Install helper**. It asks for administrator approval once. [What the helper installs](SECURITY.md)
- **Start with Windows** is a checkbox in the welcome dialog and under **Tuning & settings… → System**.
- **Check the download** against `SHA256SUMS.txt` with `Get-FileHash .\SparkHelper-*-win-arm64*.zip -Algorithm SHA256`.
- **A smaller download:** the `-fx.zip` needs the Windows Arm64 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).

## Everyday use

- **Tray.** Closing the window leaves SparkHelper in the notification area; left-click the icon to bring the dashboard back. **Tuning & settings… → System → Start with Windows** starts it at sign-in.
- **Watch a workload.** **Always on top** keeps the dashboard over other windows. **Hover ball** is a small floating monitor: drag it, click it to open the dashboard, right-click it to switch profile.
- **Keys.** Ctrl+1 to Ctrl+3 apply the profiles in the dashboard. Ctrl+Alt+Shift+P cycles them from anywhere.
- **Command line.** `spark.exe` sits next to the app and does everything the app does, with JSON output for scripts. [CLI reference](docs/CLI.md)

```powershell
.\spark.exe status
.\spark.exe probe
.\spark.exe tune
```

## Tuning & settings

Every CPU, GPU, cooling and system option is in one window. Each has an **ⓘ**: hover it to read what the option does and when it takes effect.

<a href="docs/images/settings.png"><img src="docs/images/settings.png" width="760" alt="The Tuning and settings window: CPU sliders for maximum processor state and energy preference, boost policy and frequency cap; GPU clock cap and tuning helper; refresh rate, Windows cooling policy and firmware thermal preset; system switches. Every option has a small information icon."></a>

## More features

- **Unified memory planner.** **Plan split…** shows how much memory to reserve for the GPU for a game or a local model, sized for the memory your laptop has. [Why it does not change the split itself](docs/FAQ.md#why-doesnt-it-change-the-ramvram-split-itself)
- **Load test and history.** Run every CPU core, the GPU, or both at full load for a set time, and see what cooling or a tuning change does under the same load. [Load test](docs/SUSTAINED.md#load-test)
- **Firmware fan modes** where a provider knows the laptop. [Fan modes](docs/FAN.md)
- **Logging.** Record every reading to CSV, including NPU watts, from **Tuning & settings… → System**.
- **Battery and display.** Battery health and estimated runtime, **Lid: keep on** for closed-lid work, an optional 60 Hz refresh rate in Battery Saver, and Battery Boost through the NVIDIA app.
- **Alerts.** Notices for profile switches, and for display stalls that Windows records. [Display-stall FAQ](docs/FAQ.md#the-screen-freezes--goes-black-for-a-moment)
- **Updates from inside the app.** An **Update** button appears when a newer release exists. Nothing is downloaded before you click it, and the download is checked against the release's SHA-256. [How updates work](docs/FAQ.md#how-do-updates-work)

## Contribute

SparkHelper knows one laptop well. Everything tied to a maker's firmware is a provider: one or two small classes and a line in a registry, with a worked example that is compiled and tested on every build. Contributions that implement these for another RTX Spark laptop are very welcome.

- **Add your laptop.** Firmware thermal presets, tuned profile caps, or a sustained-performance provider if your firmware lowers its budget the same way. [Provider guide with a worked example](docs/THERMAL-PROVIDERS.md)
- **Share your data.** Profile comparisons, power logs, and runs with and without sustained performance from your machine, including LLM runs. Numbers from a second laptop are worth more than another run on ours. [What to send](CONTRIBUTING.md#share-your-measurements)
- **Send a device report.** Three commands tell us what your laptop exposes. [Device reports](CONTRIBUTING.md#device-reports)
- **Report a problem or ask for a feature** in [Issues](../../issues); the GitHub button on the dashboard opens this page. Vulnerabilities go through the private process in the [security policy](SECURITY.md).

## Restore, update, remove

- **Restore.** **Restore Windows defaults** puts back the Windows power settings saved at first launch. With the tuning helper installed it also removes the GPU clock cap and returns the firmware preset to its default.
- **Update.** Use the **Update** button, **Check for updates…** in the tray menu, or `spark update`. After an update, renew the tuning helper under **Tuning & settings… → GPU → Update helper**.
- **Remove.** Restore Windows defaults, remove the helper under **Tuning & settings… → GPU → Remove**, turn off **Start with Windows**, choose **Exit** from the tray and delete the folder. Delete `%APPDATA%\SparkHelper` to remove preferences and logs too.

## Build from source

With the .NET 10 SDK for your machine's architecture, from the folder that contains `SparkHelper.slnx`:

```powershell
dotnet build SparkHelper.slnx -c Release
dotnet test SparkHelper.slnx -c Release --no-build
dotnet run --project src/SparkHelper.Cli -c Release --no-build -- --help
```

The build and tests run on Windows x64 and Arm64. On Arm64, `./build/release.ps1` creates the release ZIPs. [Development workflow](CONTRIBUTING.md#development) · [Architecture](docs/ARCHITECTURE.md) · [Changelog](CHANGELOG.md)

## License

MIT for the project's own code. [License](LICENSE) The Linux research driver `tools/linux-ec/hp_ec_ffa.c` is GPL-2.0, as marked in its source file.

SparkHelper is an independent community project inspired by [G-Helper](https://github.com/seerge/g-helper). It is not made or endorsed by HP or NVIDIA and comes with no warranty. NVIDIA and RTX are trademarks of NVIDIA Corporation.
