# Changelog

All notable changes. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions: [SemVer](https://semver.org/).

## [Unreleased]

## [0.3.6] - 2026-12-17

### Added

- **GPU first** (Tuning & settings, `spark settings set` field `gpuFirst`, off by default): while the GPU is busy, the CPU's energy preference goes to 100, so the CPU takes less of the power budget it shares with the GPU. On an MSI Prestige N16 this gave the GPU about 8 W more. It only writes a Windows power setting, so it works on every RTX Spark laptop. The profile's values come back a minute after the GPU goes idle, on exit, or at the next start after a crash.
- **Website** at https://superdistance.github.io/SparkHelper/, published from `site/` by a new workflow.
- **Tuning & settings** is a little taller to make room for the new switch.

## [0.3.5] - 2026-12-17

### Security

- **Native libraries load from System32 only.** `nvml.dll`, `nvapia64.dll`, `powrprof.dll` and the other libraries SparkHelper calls are now loaded by full path from System32. Before, a copy placed next to the executable in a user-writable folder could have been loaded, including by the elevated tuning helper.
- **Windows tools are started by full path.** `schtasks.exe` (helper install and removal), `wsl.exe` and `cmd.exe` (benchmarks) no longer rely on the search order.
- **The update window opens only this project's release pages.** A release address is now checked as a parsed URL; the old prefix test would have accepted a look-alike repository name.
- **Build pipeline:** every GitHub action is pinned to a commit, and a release build fails when the tag and the version in the source differ.

### Fixed

- **A profile switch that changes the cooling policy** re-applied the Windows power scheme up to two extra times. It is now part of the same single update as the other settings.
- **A `config.json` that cannot be read** was replaced by defaults without a trace. A copy is now kept as `config.json.corrupt` first.
- **Release ZIPs** were missing three files the README links to (`docs/POWER-BUDGET.md`, the Tuning & settings screenshot and the Linux tool's README). Packaging now fails when a packaged document links to a file that is not in the package.
- **A hotkey with a digit** (`Ctrl+Alt+1`) registered the wrong key. A single digit now means the key on the top row, and only key names are accepted.
- `spark sustained replay` on an empty CSV failed with an internal error. It now reports that there are no samples.
- Release notes in the update window lost the `#` of a line starting with an issue number.
- `spark perftest` no longer runs its WSL workload as root.
- An unknown command now also suggests `spark load`.
- The memory planner no longer leaks a tooltip each time it opens, and a benchmark's log can no longer be closed while its last lines are still arriving.

### Changed

- **Docs brought in line with the app:** the CLI reference covers `lid`, `battery-boost`, `stress` and every `sustained`, `undervolt` and `efficiency` subcommand; setting names in the FAQ match the window; the sustained-performance write-up, architecture notes and research log no longer describe older behaviour; the Linux tool's README warns about the risk of writing to the embedded controller.
- **README:** names the crash guards and the Efficiency-mode switch, says what Tuning & settings saves to a profile, and lists the documentation.
- **Social preview and load-test picture** redrawn.
- **Tests** now also cover the CLI and the app's text and parsing: the `spark settings` JSON contract, CSV replay, hotkeys, release-note text and the tray status lines (546 tests, up from 418).

## [0.3.4] - 2026-12-16

### Fixed

- **The "i" icons in Tuning & settings were off-centre.** The letter sat left of the circle's middle, and the icon sat about one unit above its label's text on the larger labels and one below on the smaller ones. The letter is now drawn around the circle's centre, and the icon lines up with the middle of the label's letters.

### Changed

- **README.** Shorter, and it leads with what the tool is for: a laptop that runs as an always-on local AI node when plugged in, and lasts longer on battery. The welcome dialog's picture is gone, the per-profile settings table is folded away, and the screenshots are at full resolution.

## [0.3.3] - 2026-12-16

### Added

- **An "i" on every option in Tuning & settings.** Each slider, list, number box and switch now carries a small "i". Hovering it shows what the option does, and clicking it shows the same text at once. The descriptions were there before, but only as tooltips on the controls themselves, which nothing pointed to. The frequency cap, the GPU clock cap and the thermal preset got fuller descriptions.
- **A welcome on first launch.** The launch that creates the settings shows one dialog: pick a profile, where the optional tuning helper is, and how to undo everything, with a checkbox for starting with Windows and a button that opens Tuning & settings. It is shown once; `SparkHelper.exe --welcome` shows it again. Existing installs do not get it.

### Changed

- **Tuning & settings is wider** (816 instead of 716 units), so the switch labels keep their full text next to the new "i".
- **README.** It now opens with why the project exists, leads with the three profiles and sustained performance, shows the Tuning & settings and Sustained performance windows, credits the NVIDIA issue where the firmware re-send was worked out, and says what contributions help most: providers for other laptops and measurements from other machines.
- **Sustained performance docs** gain three weeks of the development laptop's own telemetry with and without the controller. [Three weeks of use](docs/SUSTAINED.md#26-three-weeks-of-the-laptops-own-use-23-nov-to-13-dec-2026)

## [0.3.2] - 2026-12-16

### Changed

- **Sustained performance: the charger pause is off by default.** "Paused · Charger at its limit" stopped automatic re-sends whenever the battery charged at 10 W or more or lost charge on AC. Under GPU load a 100 W charger is at its limit most of the time, so re-sends rarely happened when they were wanted. Now re-sends continue; `spark sustained guard --charger W` turns the pause on for chargers that need it. Saved settings with the old 10 W default are switched to off once; a rate you chose yourself stays. The 30-minute hold after the charger actually cut out ("Paused · Charger unstable") remains.

### Fixed

- **Settings no longer fall back to their defaults after the tuning helper ran.** The helper is a copy of `spark.exe` that stays at the build it was installed from. When that older copy saved `config.json`, settings added in later versions were dropped and came back as defaults; this is how a charger pause that had been turned off turned itself on again. Settings a build does not know are now kept and written back unchanged. This protects from 0.3.2 on: update the helper once (**Tuning & settings… → GPU → Update helper**).

## [0.3.1] - 2026-12-16

### Added

- **Updates from inside the app.** SparkHelper asks GitHub for the latest release when it starts and once a day. When a newer release exists, the dashboard shows an **Update** button with the version number, the tray menu shows **Update to …** and a notification appears once per version. The update window shows the installed and the new version, the release date, the download size and the release notes. **Update to …** downloads the ZIP, checks its SHA-256 against the release's checksum, replaces the app's files and restarts with the same profile; a failed install puts every file back. Nothing is downloaded or installed without that click, and no administrator rights are needed.
- **Check for updates…** in the tray menu and in **Tuning & settings…**, `SparkHelper.exe --update` to open the update window, and `spark update [--json]` to compare versions from the command line.
- The `checkForUpdates` setting (**Check daily** in the update window) turns the automatic check off.
- A GitHub button at the top of the dashboard opens the project page.

### Notes

- Releases up to 0.3.0 have no updater: replace their files by hand once ([how](docs/FAQ.md#how-do-updates-work)), later versions update themselves.
- The update check is SparkHelper's only internet request. It sends no information about you or your laptop.

## [0.3.0] - 2026-12-16

The first release that is not a preview. It contains everything from the eight previews below.

### Added

- `spark settings new NAME [--from PROFILE]` copies a profile under a new name, and `spark settings delete NAME` removes a custom profile. Built-in profiles and the profile in effect can't be deleted, and AC or battery assignments that named a deleted profile move back to Efficient and Battery Saver. The tray menu and the hover ball's menu pick up added and deleted profiles without a restart.

## [0.3.0-preview.8] - 2026-12-13

### Added

- Tuning & settings → **Efficiency mode: OneDrive** keeps OneDrive and its sync service in Windows Efficiency mode.
  On the development laptop a busy OneDrive held a performance core for hours; moving it cut the CPU cores' draw from
  about 29 W to about 16 W with the same syncing going on. It is the switch for `spark efficiency suggest`.
- `spark sustained guard --charger W` sets the charging rate at or above which automatic re-sends wait (default
  10 W, 5 to 100 W, 0 = charging alone never pauses them). Re-sends still wait while the battery loses charge on AC
  and after the charger cut out.

## [0.3.0-preview.7] - 2026-12-13

### Added

- Load test: **GPU memory** (`spark load gpumem`). The GPU copies one 1 GB buffer into another instead of computing,
  so it is limited by memory traffic the way text generation with a local model is. The result gives the traffic in
  GB/s. On battery it shows what memory-bound GPU work draws beyond the GPU's own watts.

### Changed

- Sustained performance: "Paused · Charger busy" now reads "Paused · Charger at its limit", and its text says what is
  paused (automatic re-sends only), why, and when it ends (charging below 10 W, usually above 95 % charge). The FAQ
  has an entry for it.
- Load test: the system draw in the result leaves out the first seconds of a run of 20 s or longer, because the
  battery's rate reading follows a change in load about 12 s late.

- The README opens with what the app does and which profile to use, with charts of speed, system draw and work per
  watt-hour for the three profiles on battery. `tools/readme_charts.py` redraws them.
- FAQ: why System draw is much higher than CPU and GPU watts together. docs/RESEARCH.md has the measurements: LLM
  generation draws about 27 W more at the battery than a compute-only GPU load at the same GPU watts, and the extra
  follows memory traffic. The README and its charts now include system draw and tokens per watt-hour for LLM
  generation.

## [0.3.0-preview.6] - 2026-12-13

### Added

- **Load test.** Sustained performance has a **Load test** section: **CPU + GPU**, **CPU only** or **GPU only** at
  full load for 1, 5, 10 or 30 minutes, to test cooling, power limits and tuning with a load that is the same every
  time. The button of the running load reads **Stop**; when the load ends, the line below shows its averages (CPU and
  GPU watts, GPU clock, SoC peak, throughput). The load runs as a separate low-priority process and ends by itself,
  with Stop, or when SparkHelper exits. The GPU load is a Direct3D compute shader: nothing else has to be installed,
  and it holds 16 MB of GPU memory.
- `spark load [cpu|gpu|both|idle] [--seconds N] [--cool-to C]` is the same load from the command line, with readings
  every 5 s and a `Result:` line of averages. `idle` takes the readings without a load, and `--cool-to` waits until
  the SoC has cooled to a temperature first, so that runs can be compared.
- SparkHelper puts itself in Windows Efficiency mode (efficiency cores, low clocks, low memory priority) while none
  of its windows is open, and gives memory back when the last one closes. On the development laptop the tray app's
  working set went from 103 MB to between 26 and 43 MB. `EfficiencyModeForSelf: false` in config.json turns this off.

### Changed

- The hover ball's ring is always the active profile's colour, as on the profile cards and the tray icon, and grey
  while Windows defaults are restored. It used to turn amber at 90 °C, which looked like another profile; the
  temperature number still turns amber.
- The tray app runs without a background garbage-collection thread and without profile-guided re-compilation, and
  redraws the hover ball only when its picture changes.
- The README shows what the three profiles did on battery on the development laptop (draw at light load, CPU, GPU
  and local LLM speed); docs/RESEARCH.md has the full table. The profiles themselves are unchanged.

### Fixed

- Opening Sustained performance or Tuning & settings while that window was minimized left it minimized.

## [0.3.0-preview.5] - 2026-12-13

### Changed

- Memory planner: the recommended split is sized for the workload, not for what is set now. Before, an allocation
  that was large enough was always the recommendation, so a machine set to 96 GB was told to keep 96 GB for every
  workload. The notes now say how the current allocation compares: how much of it would sit unused and what Windows
  would get back, or how far it falls short.
- Memory planner: games and desktop work are sized for the installed memory. Gaming plans 16 GB on a 32 GB machine,
  24 GB on 64 GB and 32 GB on 128 GB; desktop plans 4 GB up to 32 GB installed and 8 GB above. Model workloads keep
  their fixed sizes. The workload list shows each size, and the **GPU memory** field follows the selected workload.
- Memory planner: the memory kept for Windows defaults to 3/8 of the installed memory, between 6 and 16 GB (it was
  16 GB on every machine, which no 32 GB machine could meet with a 16 GB GPU allocation).
- Memory planner: the recommended row in the table is in the accent colour and scrolled into view; no row is
  selected when the window opens.
- `spark memory plan` without arguments lists the presets with their sizes on this machine.

## [0.3.0-preview.4] - 2026-12-13

### Added

- Each profile card's tooltip lists what the profile sets (power mode, energy preference, CPU and GPU caps, firmware
  preset). Ctrl+1, Ctrl+2 and Ctrl+3 apply the three profiles from the dashboard.
- The first time the dashboard is closed, a notification says SparkHelper is still running in the notification area.
- `spark status` starts with the active profile and the auto-switch assignment.
- `SparkHelper.exe --memory` opens the memory planner, also in an instance that is already running.

### Changed

- The line under the profile cards says what is in effect ("Performance is selected", "Windows defaults are active")
  instead of always "Select a profile to apply its settings."
- Tuning & settings: the status line has two lines and its full text in a tooltip. Installing or removing the tuning
  helper reports what that means instead of file and task names.
- Sustained window: the driver's reasons for holding GPU clocks are in words ("power sharing", "platform limit")
  instead of NVML's names ("SwPowerCap", "Reliability"). The CLI and the logs keep the NVML names.

- Sustained window: the reason for the controller's state sits under its headline, **Re-arm controller** appears only
  after a fault (next to the headline), and a profile's GPU clock cap that is holding clocks reads "On · GPU clock cap".

### Fixed

- A profile's GPU clock cap is recognized when busy clocks dip below it now and then (the upper quartile of the last
  30 s is compared with the cap, not the mean), so the sustained controller does not re-send while the cap is what
  holds the clocks.

- The **Hover ball** switch on the dashboard read "off" after start although the ball was showing, until the next
  profile change.

## [0.3.0-preview.3] - 2026-12-13

### Added

- The dashboard has a **Sustained performance** row: it shows what the controller is doing ("On · Armed", "Paused ·
  Charger busy", "Off · Monitor only") and opens the Sustained window, which was reachable only from the tray menu and
  from Tuning & settings.
- The tuning helper's build is checked against the app's. After an update the dashboard says the helper is an older
  build, **Tuning & settings → GPU** shows **Update helper**, and `spark service status` prints both builds. The helper
  is a copy made at install time and nothing said so before.
- A change queued through the tuning helper now ends with what the helper did (it answers in about 10 s on AC) instead
  of "see the log for the result".
- Tooltips for every setting in Tuning & settings and for the dashboard tiles, toggles and graphs. The explanations
  existed only for screen readers.
- `spark help <command>` and `spark <command> --help` print that command's lines. `spark profile` is an alias of
  `spark mode`, and `perftest` and `draintest` both accept `--profiles`.
- Esc closes the settings, Sustained and memory planner windows and sends the dashboard to the tray. Enter in the
  frequency-cap and GPU-clock boxes applies the value.
- `SparkHelper.exe --settings` and `--sustained` open those windows, also in an instance that is already running.

### Changed

- Title bars, scroll bars, drop-down lists, menus and dialogs are dark like the rest of the app.
- **Restore Windows defaults** asks first and lists what it undoes. Its result is one summary line with every step in
  the tooltip, instead of ten steps cut off in one line. It is also in the tray menu.
- The tray menu and the hover ball's menu mark the active profile; the tray menu also marks the hover ball and puts
  **Open SparkHelper** first. After a restore the Auto-switch toggle reads "paused until you select a profile".
- Selecting a profile shows "Applying …" at once.
- On AC the fourth dashboard graph plots the metered CPU+GPU power. It was an empty "System –" box, because the
  laptop's total draw is only known on battery.
- Sustained window: the Hardware section is no longer cut off, the headline names what the controller waits for
  ("Paused · Charger busy" instead of "Paused · Checking conditions"), the selected mode is marked for screen readers
  and not by colour alone, dry run is a switch, and the chart legend says "Platform limit" instead of "0x400 limit".
  The window stays inside the screen.
- Settings wording: boost modes are in words ("Efficient aggressive"), the energy preference shows which way it leans
  ("0 · performance"), and the cooling policy choice is "Windows default" instead of "Captured default".
- Focus rings appear only while the keyboard is used, as in Windows. Windows no longer open with a white outline around
  their first control.
- The dashboard status line is readable (it was 3:1 contrast) and its full text is in its tooltip. Switches that are
  off are visible on cards.
- CLI: a mistyped command gets a one-line answer with the nearest command instead of the whole help. Wrong arguments
  print the usage line to stderr and exit with 2 (`gpu-clock` and `service` used to print it to stdout
  and exit 0). `spark status` shows "Sampling sensors…" on a console while it waits for the first readings.

### Fixed

- The hover ball's tooltip could fail to appear (the ball is never the active window) and closed every second when it
  did. The ball comes back on screen after a monitor is disconnected or its scaling changes.
- The on-screen notice is as wide as its text and appears on the screen in use.
- The dashboard graphs' headings overlapped the lines at 150–200 % scaling.
- In the Sustained window, the note that Experimental starts in dry run was overwritten by the next message.
- Alt+W was assigned twice in the memory planner.

## [0.3.0-preview.2] - 2026-12-13

### Added

- Sustained performance keep-alive (`KeepAlive`, on by default): after a verified recovery, the controller re-sends on
  the paced interval while the GPU stays loaded, instead of waiting for the next decline. Measured on the N1X: each
  re-send restores the full budget, but under load the decline restarts ~20 s later; re-sends every 30 s held 53–55 W
  where a single one fell to 41 W within 3 min. A keep-alive write that changes nothing is logged as held, not failed.
- `spark sustained resend` (one re-send now, same guards) and `spark sustained guard --rate N --keepalive on|off`.
- Support levels for laptop-specific features: **validated** (measured on this exact model), **experimental** (the
  firmware interface is present on a model nobody measured: no firmware call until the user opts in for that laptop)
  and **unavailable**. `spark fan experimental [on|off]` and **Tuning & settings → Display & fan → Enable
  (experimental)…** give the opt-in, which is stored with the provider, maker, model and board.
- A worked example of both provider types (`tests/SparkHelper.Tests/Examples/ExampleLaptopProviders.cs`), compiled and
  tested on every build, and a rewritten provider guide (docs/THERMAL-PROVIDERS.md). `PlatformIdentity` is now
  vendor-neutral: providers register a firmware-interface check in `FirmwareInterfaces` instead of adding a field.
- Sustained telemetry retention: files older than 30 days are deleted once a day (`KeepLogDays`, 0 = keep everything).

### Changed

- HP firmware thermal presets are validated only on the HP OmniBook X 14-ks (board 8F22). Until now they were used on
  any laptop with HP's BIOS WMI class, which most HP laptops have: profile switches, the helper at every logon and
  resume, Restore and Exit all wrote command 0x4C there. On other HP models they are now experimental and off by
  default. Nothing changes on the OmniBook.
- First run on any other laptop starts with generic profiles (Windows power mode, energy preference, boost and cooling
  policy only: no CPU or GPU clock caps, no firmware preset) and with auto-switch off. The tuned caps were measured on
  one laptop and were applied everywhere, including automatically on unplug.
- The GPU clock cap controls are disabled with a reason when no NVIDIA GPU answers through NVML, and `spark gpu-clock`
  says so instead of asking for elevation first. `spark battery-boost on|off` checks that the NVIDIA app reports the
  feature as supported.
- The unified-memory tile and planner are enabled only when the GPU's memory is carved out of system RAM; with a
  discrete GPU the tile shows video memory. The temperature tile reads "Hottest thermal zone" unless a provider knows
  which zone is the SoC. `spark probe` lists HP firmware probes only on HP firmware.
- Battery temperature is read only through the sustained provider that recognizes the laptop (it was an HP firmware
  call on any HP laptop). When no sustained provider matches, the message keeps each provider's reason.
- Efficiency-mode suggestions list only OneDrive.
- `spark service status` also shows the latest helper run that changed nothing (those are logged at most hourly).

### Fixed

- Sustained performance, from the logs since the last fix (2026-12-09): three re-sends at 46–49 W with the 0x400 bit
  set changed nothing ("GPU 47 → 49 W, 0x400 100 % → 100 %") and were counted as failures, which faulted the
  controller again. A write made at a full share (≥ 45 W) that loses no power is now logged as held whether or not the
  bit is set. Losing power after a write still counts as a failure.
- Charger guard: when the battery gauge re-synced in one step (77,734 → 73,444 mWh between two samples, after holding
  its full reading all day) the log said "the battery lost 4290 mWh in 88 s", which is 175 W. It now says the gauge
  dropped in one step. The hold itself was right and is unchanged.
- Tuning helper log: under load the app starts a helper run every 2 minutes to read the battery temperature, and each
  run logged two "already active" lines: 97 % of a 1 MB log. Runs that change nothing are now logged at most once an
  hour, and the log rotates to `tuning-helper.log.1` at 1 MB.
- Sustained telemetry was never deleted (about 5 MB a day, 100 MB after 20 days). See `KeepLogDays` above.
- Sustained event log: the SoC temperature warning is logged at most once per 10 minutes. A CPU load swings the SoC
  across the 88 °C level and 3 °C back within seconds, so half of a day's events (141 of 282 on 2026-12-09) were the
  same warning. The window still shows the warning live.
- A request file left by a version before the provider registry (`sustained-request.json`) is removed.
- Sustained performance: the controller no longer faults on writes that had nothing to recover, and no longer stays
  faulted for hours under a continuous load. In the logs from 12-07 to 12-09, 68 of the 83 minutes the GPU spent
  power-limited (0x400) in episodes of 30 s or more, at ~23 W, were spent in FAULT. Six of the eight "failures" before
  those faults were writes at 47–57 W with 0x400 at 0 % (now logged as held), and two were partial wins with 0x400 at
  100 % → 29–30 % (now a recovery). The fault waited for 5 idle minutes that an agent-driven load never gave it (8 h
  on 12-07); it now also re-arms after 20 min of load (`AutoRearmBusyMin`), doubling the wait after each repeat.
- Hover ball and System draw card: the power readout no longer looks like it doesn't add up on battery. The total
  is the battery gauge (the whole laptop), while CPU W covers only the CPU cores and GPU W only the GPU rail. While
  an LLM decoded on battery the gauge read 45 W against 12 W for CPU+GPU+NPU. The tooltip and card now show the
  difference as "not metered" (memory, SoC fabric, screen, SSD, Wi-Fi, losses), and on AC the sum is labelled
  "cpu+gpu" instead of "soc", because it never included the memory or the rest of the SoC. The Sustained window,
  `spark sustained status`, the bench table and the diagnostics notes now call the same sum "CPU+GPU+NPU" instead of
  "measured SoC power" (the `measuredSocW` CSV/JSON field keeps its name).
- Lid: turning "Lid: keep on" off, Exit and Restore Windows defaults no longer leave the lid set to Do nothing. They
  wrote back the first-run capture, which was Do nothing on this laptop, so closing the lid never slept. Turning the
  toggle off now sets Sleep when the capture was Do nothing, and Exit/Restore only touch the lid when the toggle was on.
- Sustained performance: no re-sends while the charger is cutting out. On 2026-11-27 (a game, 60 % battery) a
  recovered re-send took the GPU to 60 W and the charger then dropped out eight times in 100 s; every AC/battery
  switch flashed the screen and stalled the game. Two drops within 5 min, or one within 90 s of a re-send, now stop
  writes for 30 min, with a warning saying why.
- Sustained performance: re-sends only when the charger has headroom. A re-send raises the GPU budget by 30–40 W
  within seconds, faster than the charge current backs off; with the pack charging at 15–35 W that tripped the
  charger. No writes while the battery charges at ≥ 10 W, or loses charge on AC (discharge rate, or ≥ 150 mWh in
  90 s), for 3 min after the last such sample. Writes resume as charging tapers. The battery flow (Windows battery
  status, no admin needed) is in `spark sustained status` and the telemetry CSV (`charge_w`, `discharge_w`,
  `battery_mwh`).
- Sustained performance: bursty loads (16K prefill, ~7 s per prompt with ~3 s idle gaps) no longer trigger false
  re-sends or count as failed recoveries. The plateau and verification medians now use only samples inside a busy
  stretch, leaving out the prompt-start spike (65–72 W) and the ramp-down. On a recorded 24-prompt benchmark run the old rule saw
  a "67 W plateau" while every prompt ran a flat ~60 W; a replay now makes no write there, and the ab23 decode
  decline is still caught at 46 W.
- Sustained performance: the decline is detected in workloads that never show the 0x4 power-cap reason, such as LLM
  decode: power and SM clock both ≥ 8 % / 3 % below the plateau since the last write, GPU busy, SoC not heating, turbo
  at load start excluded. On a recorded four-chat decode run this re-sends ~1 min earlier, at ~46 W instead of ~40 W.
  The reference covers up to 5 min since the last write, so a slow decline no longer drags it down.
- Sustained performance: writes are spread evenly under the hourly cap (one per 3600 / `MaxWritesPerHour` s, 120 s at
  the default 30/h), instead of re-sending every ~85 s until the cap is used up and the floor sinks back to ~40 W.

- Sustained performance: a fault from re-sends that did not recover power now re-arms after the GPU has been idle for
  5 minutes (`AutoRearmIdleMin`). Before, one bad stretch left the controller faulted until someone acknowledged it,
  and later declines went uncorrected. Faults from write errors or an unresponsive helper still wait for the user.

## [0.3.0-preview.1]

- A left click on the tray icon brings the dashboard forward and restores its saved position. Close it with **×** to return it to the tray. **Always on top** in the header keeps the dashboard above other windows and remembers the choice across launches.
- Clicking the hover ball opens the dashboard. Drag to move the ball or use its right-click menu to choose a power profile.
- Profile cards now show the outcome of a switch, with details for queued, skipped and failed settings. Dashboard buttons, profile cards and switches support keyboard navigation and show focus.
- The memory planner puts the recommended GPU allocation and the NVIDIA app action together. Sustained performance shows the bottleneck and whether firmware writes are enabled, and labels the read-only GPU voltage report.
- Sustained performance now checks the measured GPU clock against the saved cap before identifying that cap as the bottleneck.

## [0.3.0-dev]

### Installation and community

- Added an MIT license for project-owned code, a first-launch guide, a CLI reference and a device-report walkthrough.
- Contributors can build and test with the .NET 10 SDK on Windows x64 or Arm64. Portable releases target Arm64.
- Release builds stage the two ZIPs and their checksums before replacing outputs. The archives include the user guides and licenses, and local files in `dist` survive rebuilds.
- `spark --version` identifies the build. Help flags return before any command runs. `spark perftest` measures current settings by default and accepts `--modes performance,efficient` for comparisons.
- The CLI captures Windows power settings before the first direct CPU or lid change so users who start with the CLI can restore them later.
- Removing the tuning helper preserves other files in its installation directory. NVIDIA app requests use a loopback endpoint, and device reports omit the endpoint URL.

### Added
- **GPU undervolt capability report** (`spark undervolt probe|watch|status|plan|reset`, Sustained performance › GPU undervolt…). Read-only NVAPI (nvapia64.dll) and NVML probes: on N1X / driver 621.24 the core voltage (~0.7-0.9 V under load) and the 127-point V/F curve are readable, but there is no core-voltage domain and every offset range is 0..0, so undervolting is unavailable and SparkHelper ships no write path. GPU core mV is recorded in sustained telemetry. A mock-tested experiment harness (0 to -50 mV in 12.5 mV steps, readback, CUDA correctness via tools/gpu_verify.py, auto-reset) is ready should a driver open the range. See docs/UNDERVOLT.md.
- **HP sustained performance** (Tuning & settings / tray › Sustained performance…, `spark sustained`). On the HP OmniBook X N1X the GPU gets its full budget (~55 W) for about 2 minutes after any HP thermal-profile write, then declines linearly to ~28 W (NVML reason 0x400) while the SoC cools: HP's platform power policy, reproduced on Windows (BIOS F.06, NVIDIA 621.24) and matching the Linux PL1 reports in NVIDIA issue #1521. The new window and CLI show hardware support, NVPCF health, AC, measured SoC/GPU power (PL1/PL2 and fan RPM are reported as unavailable: not readable on Windows), the bottleneck (normal power sharing, policy decline, platform limit, thermal, cap), a 30-minute history, diagnostics export and benchmark comparison. Modes: Monitor only (default), OEM Performance (HP Performance profile once), and Experimental: a guarded controller that re-sends the active HP thermal profile when the decline is detected — only on validated hardware (board 8F22, BIOS F.06 + DSDT hash), on AC, with SoC temperature below 92 °C (resume < 85 °C for 60 s), ≥ 60 s apart, verified in telemetry, faulting after 3 failed recoveries, with an emergency stop; dry run until explicitly approved. `spark sustained bench` records 30-minute runs (GEMM or any QFN command, optional EPP A/B) with checkpoints; `spark sustained replay` re-classifies recorded telemetry. See docs/SUSTAINED.md. Verified on Windows: one re-send restored the GPU from 29 W to 59 W, and live 20–25 min GEMM runs held ~49 W and 75–81 TFLOPS against 28.7 W and 49 TFLOPS without the controller. With the thermal guard at 95/90 °C (`spark sustained guard`) there were no thermal holds: 53.3 W and 73–81 TFLOPS, with the SoC averaging 93 °C. A battery-temperature guard (HP WMI 0x07, read by the tuning helper; default 45 °C) blocks re-sends while the pack is hot or unreadable.
- `spark settings` provides a versioned JSON contract for tooling to discover, read and edit saved settings and explicitly apply profiles. Results distinguish completed steps from queued helper work and partial failures. The tray refreshes when settings change.
- CPU watts in the CPU tile, CLI and sensor CSV when a Windows EMI rail reports CPU package or core power. The CPU tile shows when watts are unavailable.
- CPU watts on RTX Spark come from NVIDIA FrameView, which the driver installs: P-core and E-core power, no admin rights, no NVIDIA app window. The session runs only while the window, hover ball or CSV log shows watts. If FrameView is unavailable, the NVIDIA app's open Performance page is the fallback. CSV identifies the source.
- **Firmware fan mode** per profile on HP laptops (HP BIOS WMI thermal profile: Performance, Balanced, Cool, Quiet, Adaptive), applied by the tuning helper at every profile switch, at logon and after resume. The Performance profile uses the firmware's Performance fan table; on the OmniBook X N1X it removed ~13 % more heat at the same temperature limit. `spark fan mode`, and a Fan mode setting in Tuning & settings. Restore and helper removal return it to Adaptive.
- `SparkHelper.exe --exit` closes a running instance cleanly; starting the exe again shows the running instance's window.
- Per-profile Windows cooling policy for plugged-in and battery operation in Tuning & settings and `spark fan policy`.
- `spark fan trace` captures or imports Windows ACPI fan RPM events and can export them to CSV.
- **New UI without scrolling**: compact main window (profile cards, auto-switch, live tiles + graphs, memory, quick
  toggles) and a two-column *Tuning & settings* window; custom-drawn cards, tiles, toggles and buttons.
- **Hover ball**: floating per-pixel-alpha live-stats bubble (click = next profile, drag/snap, double-click = open).
- **Battery health** (design vs full-charge capacity, cycles) via the battery class driver; runtime estimate.
- `spark draintest`: idle drain and estimated runtime per profile, measured with the fuel gauge only.
- `spark events` + tray **stall alerts**: summarises display-driver black-screen live dumps and what preceded them.
- Opt-in **auto refresh rate** (60 Hz in Battery Saver, max otherwise).
- **xUnit test project** (44 tests: parsers, memory model, planner, reconciliation, config migrations, descriptions);
  CI and the release script run it.

### Changed
- Tuning helper debounces AC/battery flapping (8 s stable) and skips locked-clock calls when the cap is already active
  since the last boot / standby exit.
- Tray polls every 5 s on battery when hidden (each NVML call can wake a power-gated GPU).
- Config is written atomically (temp file + rename); migrations are a pure, testable `AppConfig.Migrate`.
- Shorter built-in profile descriptions (config v6, user-edited text kept).
- Battery Boost retries every minute while the NVIDIA app's agent endpoint is unavailable and explains why in a tooltip.

### Added (brand)
- Brand: "spark in a tuning dial" mark (`assets/brand`: SVG, 512 px PNG, multi-size `app.ico`, GitHub social preview),
  embedded as the exe/window icon; mint brand accent replaces NVIDIA green in the UI.
- Tray icon is now the spark glyph in the active profile's colour (ember / mint / sky / slate), rendered at the exact
  DPI size, readable on light and dark taskbars. `SparkHelper.exe --export-brand <dir>` regenerates all assets.

### Changed
- **Hover ball shows total, CPU and GPU watts.** The default "Total + CPU + GPU" view has a large total, with CPU (blue) and GPU (green) watts below and the SoC temperature on the ring. On battery the total is the measured system draw; on AC it is CPU + GPU + NPU ("W soc"), since nothing measures the whole system there. Right-click → Show switches to "Cycle every 3 s" (one big reading at a time, with position dots) or to a single reading. Also `hoverBallView` in `spark settings`. Text is now sized for the display's scaling.
- **Exit cleans up**: Exit from the tray (and `SparkHelper.exe --exit`) puts Windows power settings, the lid action and (with Auto refresh rate on) the display's full refresh rate back, closes the FrameView session, hover ball and tray icon, and has the tuning helper uncap the GPU and return the firmware fan mode to Adaptive. The profile choice is kept and re-applied on the next start. Windows shutdown/sign-out leaves settings in place.
- **Restore Windows defaults** now stays in effect: auto-switch no longer re-applies a profile right after it (or on the next AC/battery change or start) until you pick a profile again.

### Fixed
- Workaround for **bug check 0x19C** (WIN32K_POWER_WATCHDOG_TIMEOUT, "calling monitor driver to power on"): waking the screen while CUDA keeps the RTX Spark GPU fully loaded can hang the NVIDIA display driver. The tray app now keeps the display on while the GPU is busy (≥40 % for 5 s, released after 60 s idle); toggle "Keep screen on while the GPU is busy" in Tuning & settings or `keepDisplayOnGpuBusy` in `spark settings`.
- **GPU stuck at ~800 MHz / 6 W under load**: traced to the HP firmware fan mode Cool (also Quiet), which are power-limited tables; measured P8 at 730–890 MHz versus 1.6–2.3 GHz in Adaptive/Performance/Balanced. The fan-mode list now says "limits power", picking Cool/Quiet asks first, and a self-check warns (tray, `spark status`) when the GPU sits in P8 below 1 GHz while busy without a configured cap.
- A profile apply re-activated the Windows power scheme once per value (~16 "reset policy scheme" events per apply). Unchanged values are no longer written, and the scheme is re-activated once per apply.
- Auto-switch waits 45 s on battery before switching to the battery profile, so a short unplug does not lock the GPU to Battery Saver clocks; switching back to AC stays fast. Helper task time limit raised to 5 min.
- Settings could be lost when the tray app, the CLI and the tuning helper wrote `config.json` at the same time (each saved its own full copy). Changes are now locked read-modify-writes, and the helper's own state moved to `helper-state.json`. This also fixes re-capping the GPU after Uncap being skipped as "already active".
- Tuning & settings sliders now also apply after keyboard changes (arrows, PgUp/PgDn, Home/End), not only on mouse release.
- CSV logs write empty fields for missing values instead of "–".
- CPU watts no longer flash "unavailable" when FrameView pauses for a few seconds; the auto-switch label fits longer profile names.
- Switching profiles no longer flashes a console/Terminal window: the tuning helper task now runs non-interactively (S4U, no stored password) instead of with the interactive token. Reinstall the helper to update the task.
- FrameView is released (deinit) whenever CPU watts are not shown, not only on exit, so NVIDIA's FrameView service can stop when no other client uses it.
- `docs/RESEARCH.md`: repaired arrows, dashes and number ranges garbled by an earlier encoding round trip.
- Tuning helper on battery: the first GPU locked-clocks call can block ~40 s while the power-gated GPU wakes. GPU calls
  are now time-boxed (15 s) on a background thread, the helper logs "pending" and waits for the driver (up to 150 s),
  task triggers are queued instead of dropped, and the task time limit is 3 min (was 1 min).
- Power source is read with `GetSystemPowerStatus` (flips with the event; the battery gauge can lag).
- Helper install/uninstall stop a running helper instance first (the exe could be locked).
- Helper log now includes timing and power source, and logs errors instead of failing silently.

## [0.2.0]

### Added
- Tuned profiles **Performance**, **Efficient** (default) and **Battery Saver** with EPP, CPU frequency cap and GPU clock cap; they replace Silent / Balanced / Turbo (config migrates automatically).
- **Auto-switch** profiles on AC/battery change, remembering the last profile per power source.
- **Tuning helper**: one-time elevated install (Program Files + scheduled task) that applies the GPU cap at logon, on resume, on AC/battery change and on every profile switch without UAC prompts.
- **Memory planner** (`spark memory plan`, tray › Plan split…): recommends a RAM/VRAM split for a workload within the firmware's limits.
- Self-contained firmware allocation info: cached across NVIDIA app restarts, estimated when never seen, reconciled with DXGI (detects applied/pending restarts).
- `spark tune` capability report (NVML + NVAPI + CPPC), `spark gpu-clock`, `spark perftest`, CPU `--freq-max` / `--epp`.
- Tray app: live sparklines, on-screen notice on profile change, global hotkey (Ctrl+Alt+Shift+P) to cycle profiles, start with Windows.

### Changed
- Tray app polls every 3 s while hidden (1 s when open) and skips UI work in the tray.
- Release builds no longer compress inside the exe (≈90 MB less RAM); the zip is compressed instead.
- GPU benchmark script is piped to WSL over stdin (works from any install folder).

### Removed
- OEM-specific (HP BIOS) code — SparkHelper only uses NVIDIA and Windows interfaces.

## [0.1.0]
- First version: sensors (NVML, PDH, battery, DXGI), Windows power controls, NVIDIA Battery Boost via the NVIDIA app MCP server, unified-memory view, capability probe, CLI and tray app.
