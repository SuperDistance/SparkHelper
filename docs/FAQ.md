# FAQ

### Can SparkHelper set a TDP or GPU power limit?

Firmware sets the N1X package power budget. On the tested HP OmniBook X 14, the NVIDIA driver reports GPU power-limit control as unavailable. `spark tune` shows what your driver exposes, and a power limit is planned for the day a driver offers one. The optional HP sustained-performance controller re-sends the existing firmware profile to recover the budget that profile allowed at the start of the workload. [Sustained performance](SUSTAINED.md)

### Can it undervolt?

The tested N1X driver reports a 0 MHz clock-offset range and exposes no writable GPU voltage domain. The Efficient profile caps GPU clocks so the driver can select a lower voltage point. GPU work per watt improved by about 25–30% in the development laptop's AC benchmark. `spark undervolt probe` checks your driver, and undervolting is planned for the day a driver opens it. [GPU voltage capabilities](UNDERVOLT.md)

### Can it control the fan?

On compatible HP firmware, SparkHelper switches the HP thermal profile, which selects one of the firmware's preset fan tables. The Performance profile selects the firmware's Performance table. Efficient and Battery Saver use the Adaptive default. On the tested OmniBook X, the Performance table removed about 13% more heat at the same 98 °C limit. Set it in **Tuning & settings… → Display & fan → Saved thermal preset** or with `spark fan mode`, using the tuning helper or an elevated CLI. Profiles also set Windows cooling policy, whose effect depends on firmware. On the tested OmniBook X, Windows cooling policy changes left fan speed unchanged. [Fan control](FAN.md)

### Why are CPU watts unavailable?

SparkHelper first looks for a Windows CPU Energy Meter rail. On the tested RTX Spark laptop, it reads P-core and E-core power from **NVIDIA FrameView**, which the driver installs. FrameView works with regular user permissions and starts an NVIDIA service and helpers while a session is open (about 160 MB on the tested laptop). SparkHelper uses FrameView while its main window, hover ball or CSV logging needs CPU watts. It releases its FrameView session when those features are inactive. Other clients, including the NVIDIA app, can keep the service running.

If FrameView is missing or fails, SparkHelper falls back to the **CPU Power** tile in **NVIDIA app → System → Performance**, which must stay open and unminimized. Run `spark status` to see the source or why watts are unavailable. [Research notes](RESEARCH.md)

### Why is System draw much higher than CPU and GPU watts together?

**CPU cores** and **GPU** are the power of two supply rails: the processor cores and the GPU. **System draw** is everything the battery delivers, so it also holds the screen, the memory, storage, Wi-Fi, the fans, the rest of the processor chip and the losses of the voltage converters. None of those has a sensor on the tested laptop. The dashboard shows their sum as **unmetered**.

On the HP OmniBook X 14-ks the unmetered part is about 9 W at rest and 13 to 18 W under CPU and GPU loads that only compute. Work that streams a lot of memory adds much more: while a local LLM generates text, the GPU reads about 20 W and the whole laptop 64 W, so about 40 W is unmetered. The extra follows the amount of data moved through memory, not the CPU or GPU watts. CPU and GPU loads that only copy memory show the same effect (`spark load gpumem`). Heavy CPU load adds to it as well: with the CPU cores at 40 W the laptop drew about 22 W more than the cores.

So a low GPU wattage during LLM work does not mean a low drain. Judge battery cost by **System draw**, which exists only on battery because it is the battery's discharge rate. [Measurements](RESEARCH.md#where-the-unmetered-watts-go-2026-12-13)

### What does "Paused · Charger at its limit" mean?

You turned the charger pause on (`spark sustained guard --charger W`), and the battery is charging at that rate or
more, or it is losing charge while plugged in. Either way the charger has no power to spare. In Experimental mode a
re-send raises the GPU's power by 30 to 40 W within seconds. On the tested laptop the charger cut out once when that
happened while it was also charging the battery, and the laptop fell back to battery power. With the pause on,
automatic re-sends wait.

The pause is off by default since 0.3.2. Under GPU load a 100 W charger is at its limit most of the time, so the pause
kept re-sends from happening exactly when they were wanted, and the charger also cut out under load without any
re-send. Settings saved by earlier versions with the old 10 W default are switched to off once.

- Only the automatic re-sends are paused. The profile, its thermal preset, clock caps and monitoring keep working.
- It ends by itself 3 minutes after the charger has power to spare again.
- `spark sustained guard --charger 0` turns the pause off. `--charger 30` sets it to 30 W of charging (5 to 100).
- `spark sustained resend` sends the preset once, whatever the charger is doing.
- With the pause off, a charger that is too small can cut out under load: the laptop then runs on battery and the GPU
  drops to its battery limits until the charger returns. After two cut-outs within 5 minutes, or one within 90 seconds
  of a re-send, re-sends stop for 30 minutes ("Paused · Charger unstable"). That hold can't be turned off. If you see
  it often, turn the pause on, or use the original charger and cable directly on the laptop.

Versions up to 0.3.0-preview.6 call this state "Charger busy".

### Why doesn't it change the RAM/VRAM split itself?

The split is stored in firmware and written only by NVIDIA's signed, elevated component behind the NVIDIA app. SparkHelper
plans the split, shows the firmware limits and detects pending restarts; you apply it in NVIDIA app › System › Advanced.

### What does the tuning helper install?

It copies `spark.exe` into `C:\Program Files\SparkHelper` and registers a scheduled task that runs with elevated privileges. Windows permissions protect the copy from changes by ordinary users. The task handles Windows auto-switch, driver clock caps and compatible HP firmware modes. Remove it using **Tuning & settings… → GPU → Remove** after restoring the Windows defaults and letting any queued tuning reset finish. [Security policy](../SECURITY.md)

### OneDrive (or another background app) keeps the CPU busy

A sync client that works through a large folder can hold one performance core for hours. On the tested laptop that
cost about 15 W on the CPU cores: 27 to 31 W with OneDrive busy, 14 to 17 W after it was moved to Efficiency mode,
with the same work still being done.

- **Tuning & settings → Efficiency mode: OneDrive** keeps OneDrive and its sync service in Windows Efficiency mode
  (efficiency cores, low clocks). `spark efficiency suggest` does the same.
- `spark efficiency add NAME` adds any other app of yours, `spark efficiency list` shows the list. The tray app
  re-applies the setting every 30 s, because Windows forgets it when an app restarts.
- Syncing takes longer in Efficiency mode. Nothing else about the app changes, and removing it from the list
  restores it at once.

Efficiency mode makes the work cheap; it does not remove it. If OneDrive stays busy while nothing is syncing, look
at what the OneDrive folder holds. On the tested laptop (2026-12-13) it held about 960,000 items, almost half of
them `node_modules`, and two things kept it busy:

- **Deletes started full rescans.** After a file or folder is deleted or renamed in the folder, OneDrive often walks
  all items again; that took `OneDrive.exe` 7 to 9 minutes at about 90 % of one core, about 8 times an hour. Git
  deletes a lock file on almost every command, and a repository inside OneDrive was the largest single trigger.
- **The sync service was stuck on long paths.** `OneDrive.Sync.Service.exe` used 85 to 95 % of one core and read
  300 to 350 MB/s from its own 1.4 GB index while it added folders with paths longer than 260 characters, 1,000
  every 5 minutes.

What helped:

- Move git data out of OneDrive. In an existing checkout, `git init --separate-git-dir C:\Users\you\source\NAME.git`
  moves `.git` out and leaves the files where they are. After that, git commands caused no rescan.
- Keep dependency folders (`node_modules`, Python environments) and deep backup trees out of OneDrive, or pack them
  into one archive. Fewer items make every rescan shorter.
- Turn the sync service off, if you do not use Microsoft Lists offline. `OneDrive.Sync.Service.exe` is separate
  from file syncing, and Microsoft's policy for it is the registry value `DisableNucleusSync`. Resetting its index
  did not help: the service came back two hours later and used about one core for days. With the policy set
  (2026-12-16) it did not start once in the 150 minutes watched, files kept syncing, and `OneDrive.exe` fell to
  0 to 1 % of a core when nothing was changing. In an administrator terminal, then restart OneDrive:

  ```powershell
  reg add "HKLM\SOFTWARE\Policies\Microsoft\OneDrive" /v DisableNucleusSync /t REG_DWORD /d 1 /f
  ```

  `reg delete "HKLM\SOFTWARE\Policies\Microsoft\OneDrive" /v DisableNucleusSync /f` and another restart undo it.
  This is a Windows policy for the whole machine. SparkHelper does not set it.

### What does GPU first do?

On the N1X the CPU and the GPU share one SoC power limit, and whatever the CPU side draws is not available to the GPU. With **GPU first** on (Tuning & settings → GPU first: GPU busy), SparkHelper sets the CPU's energy preference to 100 (most efficient) once the GPU has been busy for 10 seconds, and puts the profile's values back after a minute of GPU idle.

- **Where it helps:** GPU jobs that need little CPU, on laptops whose SoC sits at its power limit under GPU load. On an MSI Prestige N16 (Linux, the same change) the GPU got about 8 W more and GEMM ran 3–5 % faster ([measurements](https://github.com/NVIDIA/open-gpu-kernel-modules/issues/1521#issuecomment-7064414029)).
- **Where it can hurt:** CPU-heavy work that runs next to the GPU, such as CPU-assisted inference, data loading or compiling. Check your own workload with it on and off.
- **What it changes:** only the Windows setting "Processor energy performance preference policy" (AC and battery, both core classes). No firmware call, no administrator rights. It pauses with the profiles after **Restore Windows defaults**.

### Performance looks slower than expected

Check the selected profile and whether Windows Energy Saver is pinning the power mode to efficiency. Sustained GPU throughput varies with workload, temperature and firmware policy. Use `spark perftest --profiles performance,efficient` to compare profiles on your laptop. [Benchmarks](CLI.md#benchmarks)

### How do I restore my Windows power settings?

Click **Restore Windows defaults** in the main window to reapply captured Windows power settings and pause profile changes until you select a profile. The installed helper handles undoing GPU caps and returning supported HP firmware to Adaptive. Check `spark service status` for the result. **Exit** in the tray also restores your Windows settings and remembers the selected profile for the next launch. [Restore and removal](../README.md#restore-update-remove)

### The laptop froze and rebooted (0x14F) after pressing the power button during a GPU job

Bug check **0x14F PDC_WATCHDOG_TIMEOUT** means a component did not answer in time while Windows was entering Modern
Standby. On the HP OmniBook X N1X (2026-11-24) the power button was pressed while CUDA kept the GPU 94 % busy, and the
hung client was Windows' process-lifetime manager (PLM, `ModernExecServer.dll`) while it was pausing apps. It is a
standby transition under GPU load, like 0x19C, not overheating: the SoC was at 80-92 °C and the battery at 36 °C.

Turn on **Tuning & settings › No sleep: GPU busy** (`noSleepOnGpuBusy` in `spark settings`). While on AC and the GPU is
busy, the power button and lid then do nothing; they are restored a minute after the GPU goes idle, on exit, and on the
next start after a crash. Battery behaviour is not changed. Otherwise, let GPU jobs finish before sleeping the laptop.

### The laptop crashed (blue screen 0x19C) after waking the screen during a long GPU job

Bug check **0x19C WIN32K_POWER_WATCHDOG_TIMEOUT with parameter 1 = 0x50** means Windows called the display driver to power
the screen back on and the call never returned. On 2026-11-22 this happened three times on the HP OmniBook X N1X
(driver 32.0.16.2124). Each time the screen had turned off while the GPU was fully loaded by CUDA, then woke: a locked
session turns the display off after 30 s and can enter Modern Standby, and touching the touchpad wakes it. The same wake
with the GPU lightly loaded did not crash. The Windows dump points to the display driver's monitor power-on call.

**Tuning & settings… → System → Screen on: GPU busy** is enabled by default. After the GPU reaches 40% utilization for about five seconds, the tray app holds a Windows "display required" request, visible in `powercfg /requests`. It releases the request after utilization stays below that threshold for a minute. Avoid locking the laptop or closing the lid during a long GPU run. For an NVIDIA support report, the dumps are in `C:\Windows\Minidump`.

### The screen freezes / goes black for a moment

On the RTX Spark laptop tested here, Windows recorded *black-screen live dumps* (codes 0x1A8 / 0x1B8, in
`C:\Windows\LiveKernelReports\WATCHDOG`) when the display driver fails to bring the screen back. On the development
machine this happened 19 times in one day — **hours before SparkHelper was first run** — after Modern Standby exit, after
AC/battery changes and during heavy GPU work.

What SparkHelper does about it:
- `spark events` lists every stall and what happened just before (standby, AC/battery change, or GPU work) — attach it to
  an NVIDIA bug report together with the dump files.
- The tray app alerts you when a new stall is recorded, so it is not mistaken for SparkHelper misbehaving.
- The tuning helper waits for a stable power source, with a longer wait before switching to battery. It skips GPU clock calls when it has already recorded applying the current cap and the system has stayed awake.

What you can do: check the USB-C cable/charger if `spark events` shows many AC/battery changes within seconds (a loose
connection makes the display driver re-initialise each time), keep the NVIDIA driver up to date, and leave
*Auto refresh rate* off (display mode changes are also driver transitions).

### Where do logs and settings go?

SparkHelper stores settings and diagnostic logs locally under `%APPDATA%\SparkHelper`. It sends no telemetry. Its one internet request is the update check: the tray app asks `api.github.com` for this project's latest release when it starts and once a day, and sends nothing about you or your laptop with it ([how updates work](#how-do-updates-work)). The NVIDIA app integration can use the local endpoint on `127.0.0.1` for Battery Boost.

### How do updates work?

The tray app asks GitHub for the latest published release when it starts and once a day while it runs. Pre-releases are never offered. When the release is newer than the installed build, the dashboard shows an **Update** button with the version number, the tray menu shows **Update to …**, and a notification appears once for that version.

The update window shows the installed version, the new version with its date and download size, and the release notes. **Update to …** is the confirmation. SparkHelper then:

1. Downloads the ZIP that matches your install (self-contained or `-fx`) from `github.com/SuperDistance/SparkHelper/releases`. It refuses any other address.
2. Compares the file's SHA-256 with the checksum the release publishes, and stops if they differ or if the release publishes none.
3. Replaces the files in its own folder. Files in use are moved aside first; if any file can't be placed, everything is put back.
4. Restarts. The active profile and your settings stay as they are, and the moved-aside files and the download are deleted.

The update needs no administrator rights and doesn't touch the tuning helper: update that with **Tuning & settings… → GPU → Update helper** when the dashboard says it is an older build.

To turn the automatic check off, switch **Check daily** off in the update window or run `'{"checkForUpdates":false}' | .\spark.exe settings set`. **Check for updates…** and `spark update` keep working. `spark update` only compares versions; it installs nothing.

To update by hand, choose **Exit** from the tray, replace the extracted files with the new ZIP's contents and open `SparkHelper.exe`. Do the same when SparkHelper can't write to its own folder; the update window says so and links to the release page.
