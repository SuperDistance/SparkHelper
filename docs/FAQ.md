# FAQ

**Can SparkHelper raise the TDP / power limit?**
No. On the N1X the package budget is owned by firmware and the driver reports power limits as not supported. Every lever
SparkHelper has can only *lower* power. `spark tune` shows what your driver allows.

**Can it undervolt?**
Not directly — the driver exposes no voltage domains and a 0..0 clock-offset range. Capping the GPU clock has the same
practical effect (lower voltage point, ~25–30 % better perf/W), which is what the Efficient profile does.

**Can it control the fan?**
Yes, by choosing the firmware's fan table, not by drawing a curve. On HP laptops each profile sets the HP **thermal profile**, the same switch HP's own software uses. The Performance profile selects the firmware's Performance fan table; the others keep the firmware's Adaptive default. On the HP OmniBook X N1X it removed about 13 % more heat at the same 98 °C limit. Change it per profile in Tuning & settings → Display & fan → Fan mode, or with `spark fan mode`. It needs the tuning helper (admin). Profiles also set Windows System Cooling Policy, but on this HP the firmware ignores that for fan speed. [Fan control](FAN.md)

**Why are CPU watts unavailable?**
SparkHelper first looks for a Windows CPU Energy Meter rail. RTX Spark laptops have none, so it reads P-core and E-core power from **NVIDIA FrameView**, which the NVIDIA driver installs. No admin rights are needed and the NVIDIA app does not have to be open. FrameView starts a small NVIDIA service and helpers (about 160 MB) while a session is open. SparkHelper reads it only while its window, the hover ball or CSV logging is showing watts; hidden in the tray it releases FrameView and NVIDIA's service stops within seconds. The NVIDIA app is also a FrameView client, so while it is open the service keeps running regardless. If FrameView is missing or fails, SparkHelper falls back to the **CPU Power** tile in **NVIDIA app → System → Performance**, which must stay open and unminimized. Run `spark status` to see the source or why watts are unavailable. [Research notes](RESEARCH.md)

**Why doesn't it change the RAM/VRAM split itself?**
The split is stored in firmware and written only by NVIDIA's signed, elevated component behind the NVIDIA app. SparkHelper
plans the split, shows the firmware limits and detects pending restarts; you apply it in NVIDIA app › System › Advanced.

**Is the tuning helper safe?**
It is a copy of `spark.exe` in `C:\Program Files\SparkHelper` (only administrators can modify it), run by a scheduled
task that reads two numbers from your config and clamps them to the driver's range. See [SECURITY.md](../SECURITY.md).
Remove it any time with Tuning › Remove.

**Performance looks slower than expected.**
Check that Windows Energy Saver is off (it pins the power mode to efficiency) and that you are on the Performance profile.
Sustained GPU throughput varies with the firmware's thermal state; run `spark perftest` a few times.

**How do I undo everything?**
Exit SparkHelper from the tray: it restores the Windows power settings and lid action it changed, uncaps the GPU and returns
the firmware fan mode to Adaptive (through the tuning helper). Your profile is remembered and re-applied the next time it
starts. **Restore Windows defaults** does the same without exiting. To remove the helper too, use Tuning › Remove.

### The laptop crashed (blue screen 0x19C) after waking the screen during a long GPU job

Bug check **0x19C WIN32K_POWER_WATCHDOG_TIMEOUT with parameter 1 = 0x50** means Windows called the display driver to power
the screen back on and the call never returned. On 2026-11-22 this happened three times on the HP OmniBook X N1X
(driver 32.0.16.2124). Each time the screen had turned off while the GPU was fully loaded by CUDA, then woke: a locked
session turns the display off after 30 s and can enter Modern Standby, and touching the touchpad wakes it. The same wake
with the GPU lightly loaded did not crash. It is a display-driver problem, not a SparkHelper setting.

Workaround: **Tuning & settings → System → Keep screen on while the GPU is busy** (on by default). While the GPU is ≥40 %
busy the tray app holds a Windows "display required" request (visible in `powercfg /requests`), so the screen does not turn
off or drop into standby under load; it is released a minute after the GPU goes idle. Avoid locking the laptop or closing
the lid in the middle of a long GPU run, and attach the dumps in `C:\Windows\Minidump` to an NVIDIA bug report.

### The screen freezes / goes black for a moment

On current RTX Spark drivers Windows records *black-screen live dumps* (codes 0x1A8 / 0x1B8, in
`C:\Windows\LiveKernelReports\WATCHDOG`) when the display driver fails to bring the screen back. On the development
machine this happened 19 times in one day — **hours before SparkHelper was first run** — after Modern Standby exit, after
AC/battery changes and during heavy GPU work. It is a driver/platform issue, not caused by a profile.

What SparkHelper does about it:
- `spark events` lists every stall and what happened just before (standby, AC/battery change, or GPU work) — attach it to
  an NVIDIA bug report together with the dump files.
- The tray app alerts you when a new stall is recorded, so it is not mistaken for SparkHelper misbehaving.
- The tuning helper waits until the power source has been stable for 8 s and skips GPU clock calls when the cap is
  already active, so it does not poke the driver during a transition.

What you can do: check the USB-C cable/charger if `spark events` shows many AC/battery changes within seconds (a loose
connection makes the display driver re-initialise each time), keep the NVIDIA driver up to date, and leave
*Auto refresh rate* off (display mode changes are also driver transitions).

**Does it collect data?**
No telemetry, no network access except the optional local NVIDIA app endpoint on `127.0.0.1`.
