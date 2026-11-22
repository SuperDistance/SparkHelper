# FAQ

**Can SparkHelper raise the TDP / power limit?**
No. On the N1X the package budget is owned by firmware and the driver reports power limits as not supported. Every lever
SparkHelper has can only *lower* power. `spark tune` shows what your driver allows.

**Can it undervolt?**
Not directly — the driver exposes no voltage domains and a 0..0 clock-offset range. Capping the GPU clock has the same
practical effect (lower voltage point, ~25–30 % better perf/W), which is what the Efficient profile does.

**Can it control the fan?**
No fan curve or RPM is exposed on tested machines. Profiles set the Windows cooling policy (Active = fan ramps before the
CPU throttles).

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
System › Restore Windows defaults, then Tuning › Remove. GPU clock caps also reset on reboot.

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
