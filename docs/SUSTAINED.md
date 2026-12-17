# HP sustained performance (RTX Spark N1X)

Why the GPU on the HP OmniBook X 14 N1X runs at full power for a few minutes and then drops to about half, what
SparkHelper shows about it, and the guarded, opt-in controller that can keep the full budget.

> **Experimental, and for one laptop.** The controller re-sends an undocumented HP firmware command. It was validated on
> the HP OmniBook X 14-ks with board 8F22 and BIOS F.06 only, it is off until you approve it, and on every other laptop
> or firmware this feature only monitors. It keeps the SoC at its full power budget for longer, so the laptop runs hotter
> (up to the 92–95 °C guard) and louder. SparkHelper is not made or endorsed by HP or NVIDIA and comes with no warranty.

The HP behavior described here is implemented by the built-in `hp-n1x` provider. Other OEMs can supply their own sensors, decline signature and recovery logic. [Contributor guide](THERMAL-PROVIDERS.md#add-a-sustained-performance-provider)

**Short answer:** this is HP's platform power policy, not heat, and it happens on stock Windows too. After any HP
thermal-profile write, the SoC keeps its full budget for about 2 minutes. The budget then shrinks linearly for about
6 minutes until the GPU sits at about 28 W instead of about 55 W. Re-sending HP's thermal-profile command (WMI 0x4C)
restarts the budget. SparkHelper can do that from Windows through HP's own WMI interface. It does so only in an
explicitly approved Experimental mode, under guards, and the mode is off by default.

**Verified on this laptop (23 Nov 2026):** one re-send took the GPU from **29 W to 59 W** and cleared the 0x400
limit (100 % → 0 %) within 20 s. With the controller live, 20–25 minute fp16 GEMM runs held **~49 W and 75–81
TFLOPS**, against **28.7 W and 49 TFLOPS** without it: about +55–60 % sustained throughput. The limit is now heat
and the 92 °C guard, not HP's policy (§2.5).

<a href="images/sustained.png"><img src="images/sustained.png" width="760" alt="Sustained performance window in Experimental mode: automatic firmware writes are on and armed, with live readings, recovery activity, the load test buttons and a 30-minute history of GPU and CPU watts."></a>

## 1. What is verified where

| | Source | Status |
|---|---|---|
| PL1 starts at ~80 W and falls ~0.05–0.1 W/s to a 45 W floor; PL2 stays at 95 W; GPU falls from ~52 W to ~23 W; NVML reason 0x4 becomes 0x400 while temperatures fall | [NVIDIA open-gpu-kernel-modules issue #1521](https://github.com/NVIDIA/open-gpu-kernel-modules/issues/1521), opened by seankd3 (lozzamatron, kk1987, 14–16 Nov 2026). HP OmniBook X 14, BIOS F.02 and F.06, **Linux** | Reported by others (Linux) |
| Re-sending the thermal profile (even the same value) resets PL1 to ~80 W. 60 s resends let PL1 sag 3–6 W | Same issue (lozzamatron, kk1987) | Reported by others (Linux) |
| With resends: SoC ~97 °C, fan ~3,900/4,500 rpm, GEMM 73–75 TFLOPS sustained. Panel flicker seen during a firmware cut to ~500 MHz on the default profile | Same issue | Reported by others (Linux) |
| A daemon reads PL1 from SoC memory at `0x1C238000+0x160` via `/dev/mem` every 5 s and calls STPS through a temporary SSDT when PL1 < 76 W, unless the SoC is ≥ 95 °C | [zyyangzy/spark-dashboard](https://github.com/zyyangzy/spark-dashboard) `extras/hp-omnibook-x14` (MIT). Audited in §6, no code reused | Third-party workaround (Linux) |
| **The decline happens on Windows 11 (build 28000) with the stock NVIDIA 621.24 driver and a healthy NVPCF** | This project, HP OmniBook X 14-ks000, BIOS F.06, 22–23 Nov 2026 (§2) | **Reproduced on this machine** |
| HP WMI 0x4C write → `\_SB.WMID.STPS` runs the EC mailbox sequence (0x95, value, 0x0E) on every call, even when the value doesn't change | Live DSDT (SHA-256 `1b7cdbc1c80179f7…`, byte-identical to the analysed dump) | **Verified from firmware code** |
| A Windows WMI 0x4C write restores the budget after the decline | This project, 23 Nov 2026: GPU 29 → 59 W, 0x400 100 % → 0 % within 20 s; 18 re-sends over three runs each restored ~57 W (§2.5) | **Reproduced on this machine** |
| PL1/PL2 readable on Windows | Only the firmware's `\_SB.FFA0._DSM` reads the SPBM block; Windows exposes no interface for it | **Not available.** Reported as unavailable, never estimated |
| Fan RPM on Windows | No tachometer interface for applications (see FAN.md) | **Not available** |
| Battery pack temperature on Windows | Windows' battery IOCTL rejects `BatteryTemperature`. HP WMI 0x07 (`\_SB.WMID.GBIF`) returns the EC's pack temperature in whole °C, bytes 10–11 (EC word 0x39D, deci-Kelvin). Admin only | **Available through the tuning helper** |

## 2. Measurements on this machine (Windows)

All measured on AC with the 140 W adapter, NVIDIA 621.24, NVPCF 32.0.16.1679 running. Load: fp16 GEMM
(8192³, PyTorch in WSL) or the vLLM BetterBench QFN workload. Telemetry from NVML and the ACPI thermal zones.

### 2.1 Decline after a profile write (GPU-only GEMM, fan mode Performance)

The HP thermal profile was written at 23:42:55. GEMM ran from 23:44:42 with GPU clock caps (not limiting) of 2000,
1800, 1600 and 1400 MHz, 5 minutes each.

| Minutes after load start | GPU W | GPU MHz | TFLOPS | 0x400 share | GPU °C |
|---|---|---|---|---|---|
| 1 | 57.1 | 1756 | 83.6 | 0 % | 82 |
| 2 | 51.7 | 1656 | 81.1 | 0 % | 82 |
| 3 | 46.5 | 1546 | 72.1 | 0 % | 80 |
| 4 | 41.1 | 1393 | 64.6 | 0 % | 78 |
| 5 | 36.2 | 1220 | 58.7 | 5 % | 74 |
| 6 | 31.2 | 1122 | 53.7 | 89 % | 71 |
| 7–20 | 27.4–27.8 | ~1040 | 48.6–50.9 | 100 % | 62–64 |

The decline is about 5 W/min of GPU power (~0.09 W/s), the same rate as the Linux PL1 reports. The temperature
*falls* throughout, so it is not thermal throttling. Clock caps of 1400–2000 MHz don't change the floor, so this is a
power budget, not a voltage or clock limit. Replay: `spark sustained replay` classifies this run as about 24 %
PolicyDecline and 70 % PlatformLimit.

### 2.2 The same with HP's default mode (vLLM QFN benchmark, Windows defaults)

Fan mode Adaptive was written at 22:46:48 by Restore. The QFN BetterBench run used the GPU from 22:47.

- 22:47–22:55: GPU 2.0–2.4 GHz at up to 54.7 W, 80–84 °C.
- About 22:48–22:57: decline.
- From 22:57: GPU 22–30 W at P4 1.2–1.6 GHz, 61–63 °C, 0x400 in 617 of 996 busy samples.

**The Performance fan mode does not cause the decline.**

### 2.3 Fan modes over short runs, and indirect evidence that writes reset the budget

These were 60 s CPU+GPU loads with 2 min cooldowns. The fan mode was really applied each time (helper log).

| Fan mode | GPU W | TFLOPS | CPU+GPU+NPU W | Max SoC °C |
|---|---|---|---|---|
| Performance (2 runs) | 46–48 | 69–73 | 59–63 | 86–94 |
| Adaptive (Windows default, 2 runs) | 39–40 | 59–61 | 57 | 98, short P8 drops |
| Balanced | 46 | 72 | 60 | 83 |

The two passes give **indirect** evidence of the reset. In this pass the profile was written before every run, and
power stayed at 57–63 W for 16 minutes. In an earlier pass the helper skipped the write ("already active") and power
fell from 52 W to 32 W over 12 minutes. The cooldowns also differed (30 s vs 120 s), so this suggests the reset works
on Windows but does not prove it. §8 lists the direct test.

### 2.4 What this means for "~50 W GPU"

The NVIDIA issue reports PL1 = 80 W with the GPU at ~50–53 W while the CPU uses part of the budget. A steady ~50 W GPU
reading with reason 0x4 (SwPowerCap) is therefore **normal SoC power sharing at the full budget**, and SparkHelper
classifies it as such and never acts on it. The problem state is GPU ≈ 23–28 W with reason 0x400 while the SoC cools.

### 2.5 The controller, live (Experimental mode)

Setup: three runs on 23 Nov 2026, fp16 GEMM, Performance profile (HP Performance fan mode, EPP 0), tray-app
controller, writes through the tuning helper, default guards (pause at 92 °C, resume after 60 s below 85 °C, ≥ 60 s
between writes). Run 1 used dry run for 11 min, then went live. Runs 2 and 3 were live from the start, and run 3 had a
1650 MHz GPU cap.

| | GPU W | MHz | TFLOPS | Measured CPU+GPU+NPU W | SoC avg / max °C | 0x400 |
|---|---|---|---|---|---|---|
| Burst, 0–2 min after a profile write | 58.3–58.6 | ~1780 | 77–87 | ~61 | 91–92 / 95 | 0 % |
| Floor, dry run (run 1, 7–11 min) | **28.7** | 1109 | **49** | 31 | 68 / 71 | 84 % |
| Run 1 live (11–25 min) | **48.9** | 1619 | 75–81 | 51.6 | 86 / 93 | 5 % |
| Run 2 live (2–20 min) | **49.2** | 1629 | 65–79 | 51.9 | 88 / 94 | 0 % |
| Run 3 live, 1650 MHz cap (2–20 min) | 46.7 | 1526 | 62–77 | 50.1 | 88 / 94 | 0 % |
| **Run 4 live, guard 95/90 °C (2–20 min)** | **53.3** | 1678 | **73–81** | 56.0 | 93 / 94.9 | 0 % |

- **The reset is real on Windows.** The first live write came at the floor: the helper re-sent the Performance profile
  at 10:10:06, and within the 20 s verification window the GPU went 29 → 59 W with 0x400 at 0 %. All 17 later writes
  restored ~57 W.
- **Heat is the limit now.** At the full budget the SoC reaches 92–94 °C in 1–2 minutes. The guard then waits for 60 s
  below 85 °C (~4 min), while the decline continues to ~37 W. The result is a saw-tooth between 37 and 58 W, averaging
  ~49 W. Raising the guard (pause 95 °C, resume 90 °C, still 9 °C under the firmware's `_HOT` of 104 °C) would shorten
  the holds. That is a choice for the user, not a default.
- **Guard 95/90 °C (run 4, approved by the user for testing).** There were no thermal holds. The controller re-sent
  every 70–90 s at 51–52 W (12 writes, 12 recovered), and the GPU held 53.3 W, +8 % over the 92/85 runs, at a steadier
  73–81 TFLOPS. The cost is heat: the SoC averaged 93 °C and was at or above 92 °C 77 % of the time, peaking at 94.9 °C.
  That is still under the 95 °C pause and 9 °C under the firmware's `_HOT`. The default stays 92/85; set 95/90 with
  `spark sustained guard --suspend 95 --resume 90`.
- **Battery temperature under sustained load** (23 Nov 2026, guard 95/90 °C, fp16 GEMM, controller live, room temperature,
  on AC at ~95 %): the pack went from 34 °C to 40 °C in the first 15 min (~0.4 °C/min), then **held at 40 °C** for the
  next 12 min. That is 5 °C under the 45 °C guard, so the guard did not have to act. GPU 50.9 W and 74–75 TFLOPS on
  average; 8 re-sends, all recovered. The SoC averaged 91 °C and peaked at 97.9 °C: the 95 °C guard stops new re-sends,
  but the burst after the last one carries the SoC a few degrees further (firmware _HOT 104 °C).
- **A GPU clock cap didn't help.** At 1650 MHz the SoC still reached 92 °C. Throughput was similar at slightly lower
  power, so the cap is not a default.
- **Fixes found live:**
  - Detection was late. The controller now also fires when the GPU is still power-capped, not heating, and ≥ 10 %
    below the power reached after the last verified re-send. The trigger hold is now 10 s.
  - LLM decode never shows the 0x4 power-cap reason (it reports 0x1), so that trigger never fired there, and on
    2026-11-26 (four-chat greedy decode) the re-sends came only when 0x400 appeared, at ~40 W, ~1.5 min into each
    decline. A second early trigger needs no reason bits. It fires when the last 20 s are ≥ 8 % below in power
    **and** ≥ 3 % below in SM clock, compared with the best 20-s median since the last write, with the GPU busy and the
    SoC not heating. A lighter workload lowers power but not the clock. The first 40 s of a load are left out of the
    reference, since the ~64 W turbo there is not the sustained budget. Replayed on that run: re-sends at ~46 W, about
    a minute earlier. On the previous day's uncorrected telemetry, all 10 of its decisions fell in real declines.
  - The live re-test (12:17–12:29) raised the 10th-percentile power from 40.2 to 43.7 W, with time under 44 W down from
    29 % to 11 %. It exposed two more issues. The first trigger was late, because its reference slid down with the
    decline inside the 2-min window and the clock fell only ~2 % per 8 % of power. It now looks back up to 5 min since
    the last write and needs 2 % less clock (replay: 12:22:09 at 48 W instead of 12:22:55 at 44 W). Also, the budget
    declined again ~85 s after each re-send, which is ~42 writes an hour, over the 30/h cap. Writes are now spaced
    evenly at 3600 / `MaxWritesPerHour` s (120 s by default), so the floor stays the same hour after hour instead of
    collapsing once the cap is used up. Raise the cap (up to 60) for a faster cadence.
  - **Plateau re-send experiment (2026-11-26, fp16 GEMM in WSL, tray controller paused, re-sends by hand):**

    | Time after load start | Writes | GPU power (10-s medians) |
    | --- | --- | --- |
    | 0–140 s | none | 55–56 W |
    | 140–300 s | none | 56 → 41 W, reason 0x4, SoC cooling 82 → 75 °C |
    | 300 s | one re-send | 56 W within 10 s |
    | 320–480 s | none | decline again after ~20 s, 56 → 41 W |
    | 480–630 s | every 30 s | **53–55 W held** |
    | 650–850 s | none | 54 → 38 W |

    Every write restarts the full budget, and under load the window lasts only ~20 s. So waiting for a decline
    always gives up watts, and the cadence decides the floor. Since then the controller **keeps the budget alive**:
    after the first verified recovery of a load it re-sends on the paced interval for as long as the GPU stays loaded
    (≥ 60 % busy samples, so prompt reads with short gaps count). It stops after 30 s without load, and on thermal,
    configured-cap or Cool/Quiet limits. At 60 writes/h (60 s), the model from this run (full for ~20 s, then −0.09 W/s)
    gives a 56 → 52 W sawtooth, about 54–55 W on average, against ~51 W at 30/h.
  - Two good recoveries (50 → 57 W) were judged failures by a +15 % rule. Recovered now means +4 W, or ≥ 95 % of the
    reference.
  - The 88 °C warning repeated while the temperature hovered around it. It now has 3 °C hysteresis.
- **The AC guard fired once on a real glitch.** One sample read "on battery" during a run; no write was made.
- **The firmware's thermal trip points**, from DSDT table T105: TZ01 `_HOT` = 104 °C and `_CRT` = 105 °C. SparkHelper's
  guards are application safeguards well below them.

### 2.6 Three weeks of the laptop's own use (23 Nov to 13 Dec 2026)

Not an experiment: the sustained telemetry log (a row every 2 s) from the development laptop's ordinary use, which
was mostly LLM serving with [Basalt](https://github.com/SuperDistance/basalt-rtx-spark) and benchmark runs. Taken
are the 51 stretches on AC in which the GPU stayed at 80 % utilisation or more for at least 15 minutes (gaps up to
20 s allowed), without the first 10 minutes of each, split by what the controller was doing in each sample.

| Controller | Hours | GPU W, 10th percentile / median / 90th | CPU+GPU+NPU W, median | GPU clock, median | SoC °C, median / max |
|---|---|---|---|---|---|
| Active (armed, recovering or in cooldown) | 5.9 | 23.2 / **42.3** / 54.1 | 49.8 | 2067 MHz | 82 / 95 |
| Monitoring only, or stopped by a fault | 7.7 | 19.8 / **24.1** / 32.1 | 31.3 | 1709 MHz | 72 / 93 |
| Thermal hold | 0.5 | 22.6 / 40.6 / 52.6 | 46.6 | 1605 MHz | 89 / 98 |

- By stretch: 19 stretches with the controller active for most of the time had medians of 21.8 to 53.3 W (median
  42.1 W); 28 monitoring stretches 17.0 to 30.7 W (median 23.3 W).
- In the same period the event log holds 620 re-sends: 378 verified as recovered, 141 inconclusive and 84 judged
  failed.
- The loads were not matched. LLM serving with gaps between requests draws less than a benchmark, and which load ran
  in which mode was not controlled, so read the two rows as "what the laptop delivered", not as a controlled A/B.
  The controlled runs are in §2.5.

## 3. The HP STPS mechanism

```
Windows user mode (admin)
  root\wmi:hpqBIntM.hpqBIOSInt0(Sign "SECU", Command 2, CommandType 0x4C, Data[0] = profile)
    → Windows ACPI-WMI mapper (wmiacpi) → \_SB.WMID.WMAA → CMDT 0x4C write
      → \_SB.WMID.STPS
          if value != WTPS: WTPS = value; Notify(WMPS, 0x80)        (change notification only)
          FF-A EC mailbox (service 884a63a0-…): read 0x601; if 0xFA or 0:
            0x602 = 0x95  (sub-command: thermal profile)
            0x603 = EC value (WMI 0→1, 1→0, 2→2, 3→3, 4→5, 5→8)
            0x600 = 0x0E  (execute)
```

The EC sequence runs on **every** write, whatever the value. On Linux the community found that this restarts the
platform's PL1 budget. The EC then hands PL1/PL2/SPL/PGPU to the SoC through `\_SB.FFA0._DSM` (notification 0x2F, SPBM
block at `0x1C238000`).

The read (`GTPS`, Command 1) returns the cached `WTPS`, not the EC.

SparkHelper already used this interface for the per-profile fan mode, in the tuning helper. It writes only when the
value differs ("already active" otherwise), so ordinary use never resets the budget by accident.

There is no HP SDK for this. The HP app/myHP is not installed on the test machine, which has HP System Event Utility,
EnergyStar and several HSA helper services. `hpqBIntM` is HP's firmware WMI interface, used by HP's own software and
by Linux `hp-wmi`. Writes need administrator rights.

## 4. NVPCF on Windows

`ACPI\NVDA0820\NPCF` "NVIDIA Platform Controllers and Framework" is present, Status OK, problem code 0. Driver
`nvpcf.sys` 32.0.16.1679 (2026-08-30) is signed and the service is Running (start mode Manual).

On Linux, NVIDIA/open-gpu-kernel-modules#1521 suspects an NVPCF version mismatch (the HP firmware answers only revision 0x300). On Windows the
driver is current, and the decline happens anyway. So on this machine it is HP firmware policy, not missing NVPCF.

SparkHelper reports NVPCF health and never disables, replaces or reconfigures it. Windows exposes no PL1 telemetry or
platform power-mode selection interface through NVPCF.

## 5. What SparkHelper implements

### Telemetry: real readings or "unavailable"

| Field | Source |
|---|---|
| Model, board, BIOS | CIM (`Win32_ComputerSystem`, `Win32_BaseBoard`, `Win32_BIOS`) |
| DSDT hash | `HKLM\HARDWARE\ACPI\DSDT` (readable without admin rights) |
| Windows build, architecture | Registry, runtime |
| NVIDIA driver | NVML |
| NVPCF health | `Win32_PnPEntity`, `Win32_PnPSignedDriver`, `Win32_SystemDriver` |
| AC status | `CallNtPowerInformation` |
| GPU W, MHz, utilisation, °C, P-state, clock-event reasons | NVML |
| CPU W | Windows EMI rail or NVIDIA FrameView |
| SoC °C | ACPI thermal zone `TSOC` (firmware PTJK) |
| Battery °C | HP WMI 0x07, read by the elevated helper on every run and before every re-send. With the feature active, it is refreshed every 2 min under load. Shown with its age |
| PL1, PL2, fan RPM | **Unavailable**, with the reason |

"CPU+GPU+NPU" (field `measuredSocW`) is CPU cores + GPU + NPU from their meters: **consumption, not the limit**, and
not the whole SoC either. The memory, the SoC fabric, the screen, the SSD and conversion losses have no meter. On
battery the gauge shows the gap: 45 W against 12 W for CPU+GPU+NPU during LLM decoding (2026-12-05), ~9 W at idle.

### Classification (`ThrottleClassifier`)

It works on a 2-minute window of busy samples:

- **Idle**
- **Unconstrained**
- **Normal power sharing** (0x4, steady)
- **Policy decline in progress**: busy, GPU power falling ≥ 0.03 W/s for ≥ 60 s, SoC not heating
- **Platform limit**: 0x400 in ≥ 60 % of busy samples, not hot. Labelled as inferred, because PL1 isn't readable
- **Thermal**: SoC ≥ 95 °C, or NVML thermal bits
- **Profile GPU cap**
- **HP Cool/Quiet table**

### Modes

- **Monitor only** (default): telemetry, classification, history. The feature makes no firmware writes. Profiles still
  apply their own fan mode, as before.
- **OEM Performance**: makes the current profile use HP's Performance thermal profile, written once by the tuning
  helper. No repeated writes.
- **Experimental sustained performance**: the controller below. It needs validated hardware *and* your approval, and
  it starts in dry run.

### Controller (`SustainedController`)

States: `DISABLED → MONITORING → ARMED → RECOVERING → COOLDOWN`, plus `THERMAL HOLD` and `FAULT`.

It writes only when all of these hold:

- Experimental mode, approved, dry run off.
- Hardware validated: HP OmniBook X 14-ks, board 8F22, Arm64, the `hpqBIntM` interface present, BIOS F.06 **and** the
  DSDT SHA-256 above. Any other BIOS or ACPI code stays monitor-only.
- AC confirmed (unknown counts as no). On battery: no writes.
- SoC temperature present and plausible. Missing or stale telemetry means no writes, and a gap of more than 3 sample
  intervals forces revalidation.
- No thermal hold: writes stop at ≥ 92 °C and resume only after 60 s below 85 °C (defaults; `spark sustained guard`
  sets 85–95 °C and 75–90 °C). A warning appears at 88 °C.
- Battery below its limit, 45 °C by default (configurable 40–50 °C). Lithium-ion cells age faster above ~40–45 °C, and
  charging is normally limited above ~45 °C. The app holds the controller until the battery is 3 °C below the limit.
  The elevated helper reads the battery itself before every re-send and refuses one when it is hot **or unreadable**.
  A refusal is logged, not counted as a failure.
- The charger did not just cut out: no re-sends for 30 minutes after it cut out twice within 5 minutes, or once within
  90 seconds of a re-send. The optional charger pause (`spark sustained guard --charger 10`, 5 to 100 W, off by default)
  also holds re-sends while the battery charges at that rate or more, or loses charge on AC.
  [What the pause means](FAQ.md#what-does-paused--charger-at-its-limit-mean)
- Decline or platform-limit signature held for 10 s (the default trigger hold), judged only on samples after the previous write.
- ≥ 60 s since the last write (configurable 30–900 s) and ≤ 30 writes per hour.

Each write is **verified** in telemetry over 20 s. It counts as a success when GPU power rises by at least 4 W, gets back
to ≥ 95 % of the power the last verified recovery reached, when 0x400 drops from ≥ 60 % to ≤ 20 %, or when 0x400 at
least halves from ≥ 60 % without GPU power falling. If the GPU went idle during verification, the result is
inconclusive and isn't counted. A write made while the GPU already had a full share (≥ 45 W before the write, and no
more than 3 W lost after it) is logged as **held**, not as a failure, whether or not 0x400 was set: at that power the
bit is not the floor a re-send lifts (the floor is 23–40 W). On 2026-12-07/08 six such writes (47–57 W, 0x400
0 % → 0 %) and two partial wins (0x400 100 % → 29–30 %) were counted as failures and faulted the controller; on
2026-12-09 three more did with the bit set (46–49 W before and after). Three consecutive failures put the controller
in **FAULT**. After sleep or resume, any in-flight verification is dropped and the controller revalidates for 60 s.

A fault from re-sends that did not bring power back **re-arms by itself after the GPU has been idle for 5 minutes**
(`AutoRearmIdleMin`, 2–120, 0 = wait for the user). On 2026-11-24, after a crash and two charger dropouts, the GPU sat
at a deeper ~17 W floor that re-sends and even a Balanced → Performance switch did not lift; it cleared on its own
after the GPU had idled. The controller faulted, as designed, but then stayed faulted for two days, so every ordinary
decline after it (to 22–33 W) went uncorrected. A fault from a failed firmware write or an unresponsive tuning helper
still waits for acknowledgement.

The same kind of fault also **re-arms after 20 minutes while the GPU stays loaded** (`AutoRearmBusyMin`, 5–240,
0 = off). The wait doubles after each busy re-arm that ends in another fault (20, 40, 80, then 160 min) and resets
after a verified recovery, so a floor that re-sends cannot lift costs at most three writes per wait. On 2026-12-07 an
agent kept a local LLM server busy for 8 hours after a fault; the idle re-arm never came, and the GPU spent long stretches at
~23 W under 0x400 with no re-sends (68 of the 83 minutes of ≥ 30 s limited episodes in 12-07…12-09 were in FAULT).

All thresholds are clamped to validated ranges when loaded, so editing config.json cannot remove a guard. These are
application safeguards, not HP specifications. The firmware's own thermal protection (including `_HOT`/`_CRT`) stays
in charge.

### When the HP controller leaves a limit alone

The F.06 laptop recorded sustained NVML 0x400 at 2.51–2.56 GHz and 20–27 W. The helper confirmed the preset writes, but GPU power and clocks stayed steady. SparkHelper now requires the latest busy sample and most samples in the last ten seconds to show both 0x400 and a GPU clock below 2.4 GHz before treating that flag as the recoverable HP floor. The cutoff is specific to this provider. A missing clock reading, high clocks or a cleared flag produces an unconfirmed diagnosis and keeps monitoring. The separate power-capped decline detector and the stop after three genuine failed recoveries still apply.

### Privilege split

The tray app and CLI run unelevated. A write is a request: `%APPDATA%\SparkHelper\sustained-provider-request.json` plus a
trigger of the existing tuning-helper task. The elevated helper (`ReassertGate.HandlePending`) checks the requested provider against its own hardware probe and checks the request's age (≤ 90 s), mode, approval, dry run, hardware/DSDT, AC, Restore state, Cool/Quiet,
fresh SoC and battery temperatures, and its own rate limit. It re-sends **only** the active profile's fan-mode value and records the result in
`helper-state.json`. A forged request cannot choose the value or skip a guard.

There is no network interface, no kernel driver, no physical-memory access, and no raw EC access from SparkHelper.

### Recording

- Telemetry and event files older than 30 days are deleted once a day (`KeepLogDays`, 3–3650, 0 = keep everything).
  A day of 2-s samples is about 5 MB; before this, 20 days had grown to 100 MB. Exported diagnostics are never deleted.
- `%APPDATA%\SparkHelper\sustained\telemetry-YYYYMMDD.csv`: written while the GPU is busy or the controller is active.
  Empty field = unavailable. New recordings include the sustained provider ID for offline replay.
- `events-YYYYMMDD.jsonl`: state changes, warnings, writes, dry-run decisions, recoveries, failures.
- `diagnostics-*.json`: from Export.

## 6. Audit of the Linux workaround (reference only, no code reused)

This is zyyangzy/spark-dashboard `extras/hp-omnibook-x14` (MIT, © 2026 zyyangzy).

- `spark-pl1d` (Python, root) mmaps `/dev/mem` at `0x1C238000` and reads PL1, PL2, PTJK and PGPU every 5 s.
- When PL1 is below 76 W it loads `spark-tps.aml` through configfs. That file is its own copy of the STPS mailbox
  sequence and always sends EC value 0 (Performance).
- The temperature guard is SoC ≥ 95 °C, with no hysteresis.

Issues found:

- **AC unknown is treated as AC**, so it keeps resetting on battery when the AC read fails.
- **No verification** that a reset worked, and no cooldown beyond the 5 s loop (up to 12 EC sequences per minute).
- No plausibility check on the `/dev/mem` values (a 0 read triggers resets).
- Five consecutive exceptions latch resets off silently.
- Hard-coded addresses with no BIOS check beyond product and board name.
- No uninstaller.

SparkHelper's controller addresses each of these: AC must be confirmed, every write is verified, there's a minimum
interval and an hourly cap, fault plus acknowledgement, DSDT hash gating, implausible temperatures count as missing,
and Emergency stop works.

## 7. How to use it

### Install and update

Install SparkHelper as usual. The Experimental mode needs the **tuning helper installed from this version**
(Tuning & settings › Install helper, one UAC prompt), because the re-send runs in the helper.

### Look

- **Tray › Sustained performance…**, or Tuning & settings › Sustained performance…
- `spark sustained status`
- `spark sustained watch` (console controller and log)

### Experimental mode

1. `spark sustained mode experimental`, or the Experimental button. It starts in dry run: decisions are logged and
   drawn on the chart, and nothing is written.
2. Approve: the **Approve…** button, or `spark sustained approve --i-understand`.
3. Turn dry run off: the toggle, or `spark sustained approve --i-understand --live`.

### Emergency stop

Any of these sets monitor only, withdraws approval and turns dry run on:

- The **Emergency stop** button.
- `spark sustained stop`
- Setting `"Sustained": {"Mode": "MonitorOnly"}` in config.json.

The elevated helper refuses requests once it sees that.

### Roll back fully

1. Emergency stop.
2. Pick a profile, or Restore Windows defaults. That sets the HP profile to Adaptive and uncaps the GPU.
3. Optionally delete `%APPDATA%\SparkHelper\sustained\`. Removing the helper also returns the fan mode to Adaptive.

Nothing in the system, BIOS, drivers or NVPCF is changed. A reboot also returns the firmware to its defaults.

### Load test

**Sustained performance… → Load test** puts a full load on every CPU core, the GPU, or both, for 1 to 30 minutes.
**GPU memory** makes the GPU copy memory instead of computing.
Use it to see what a profile, a clock cap, a fan mode or the controller does under a load that is the same every time.
The button of the running load reads **Stop**. When the load ends, the line below shows its averages.

<img src="images/load-test.png" width="444" alt="Load test section with the buttons CPU + GPU, CPU only, GPU only and GPU memory, a duration list set to 5 minutes, and a note to expect fan noise and heat">

```powershell
spark load both --seconds 300              (CPU + GPU for five minutes)
spark load gpu --seconds 600 --cool-to 65  (wait until the SoC is at 65 °C or below, then ten minutes of GPU load)
spark load gpumem --seconds 120            (the GPU copying 2 GB of buffers: a load limited by memory traffic)
spark load idle --seconds 30               (the same readings without a load, as a baseline)
```

- The GPU load is a Direct3D 11 compute shader on the NVIDIA adapter. It needs no other software and holds 16 MB of
  GPU memory. It is not a model workload: its watts and clocks are comparable with other GPU loads, its throughput
  number (billions of loop iterations per second) only with itself on the same machine.
- The GPU memory load copies one 1 GB buffer into another, over and over. It does no arithmetic, so the GPU waits for
  memory the way it does when a local model generates text. Its throughput is the memory traffic in GB/s (read plus
  written). Use it on battery to see what memory-bound GPU work costs: the GPU's own watts do not show it. On the
  tested laptop it moved 228 GB/s and drew 74 W at the battery with 17 W on the GPU rail.
  [Where the unmetered watts go](RESEARCH.md#where-the-unmetered-watts-go-2026-12-13)
- The CPU load is one busy loop per logical CPU. Its throughput is in millions of iterations per second.
- The load never changes a setting. The firmware's power and temperature limits stay in charge, so expect the SoC
  near its limit and the fans at full speed.
- Started from the window, the load is a separate `spark.exe` process at below-normal priority. It ends after its
  time, with **Stop**, or when SparkHelper exits.

### Benchmarks

```
spark sustained bench --label baseline-gemm --minutes 30 --gemm
spark sustained bench --label qfn-c1-8k --minutes 30 --cmd "<your QFN benchmark command>"
spark sustained bench --label qfn-epp80 --minutes 30 --cmd "..." --epp 80     (EPP A/B; restored afterwards)
spark sustained compare <summary-a.json> <summary-b.json>
```

The harness records telemetry every 2 s and reports these checkpoints: start, 2, 5, 10, 15, 20 and 30 min, plus end.
Each has GPU W, MHz, CPU+GPU+NPU W, SoC/GPU °C, 0x400 share and TFLOPS (GEMM), along with the time spent in each
class. Tokens/s come from the benchmark tool itself. Use accepted output tokens (the BetterBench/vLLM counters), not
MTP draft tokens.

Keep these fixed across stages: checkpoint, quantisation, MTP setting, engine commit, prompts, context, output tokens,
warm-up and prompt-cache state. Also record the time of the last profile write before each run (`spark sustained
status` shows the last re-send). A run that starts within ~8 minutes of a profile write gets part of the budget for
free.

## 8. Experiments

Done (approved 23 Nov 2026):

1. **Direct reset test.** Verified: 29 → 59 W (§2.5).
2. **Controller runs, live.** Three runs of 20–25 min: ~49 W and 75–81 TFLOPS sustained, against 28.7 W and 49
   TFLOPS (§2.5).
3. **Higher thermal guard** (pause 95 °C, resume 90 °C). Tested (run 4, §2.5): GPU 53.3 W against ~49 W, no holds,
   SoC 93 °C on average. The default is still 92/85.

Still open:

4. **QFN stages A/B/C, 30 min each.** A = original settings, B = OEM Performance, C = Experimental live. Workloads:
   C1 decode 8K/32K, C2/C4 aggregate decode, cold prefill 8K/32K, mixed. Needs a free GPU.
5. **CPU EPP A/B** (`--epp 80` vs default) on QFN. The tray app's **GPU first** switch (0.3.6) makes the same change automatically while the GPU is busy. On MSI, leoank measured +8 W GPU budget at EPP 255 under a pinned
   80 W PL1. Whether it helps CPU-assisted MoE decode has to be measured, not assumed.

Expect the SoC to run near the firmware's limits (~95 °C) and the fans to stay loud while the budget is held. The
community saw 97–98 °C and one report of display flicker during a firmware cut on the default profile. The controller
stops writing at 92 °C, but the firmware decides the actual temperatures.

## 9. Answers to the questions

- **Is the HP at its maximum supported PL1?** Only for about the first 2 minutes after a profile write. PL1 itself
  can't be read on Windows. The GPU's behaviour matches the Linux PL1 decline exactly.
- **Why only ~50 W GPU?** At full budget, ~50–57 W is the GPU's normal share (reason 0x4). The real loss is the floor
  at ~23–28 W.
- **Does Windows reduce PL1 over time?** Yes, on this machine. It's reproduced with both the Performance and Adaptive
  fan modes, on both GEMM and QFN.
- **Is NVPCF working?** Yes: device OK, driver running and signed.
- **Power policy, heat or compute?** Policy. Temperatures fall during the decline, and caps don't change the floor.
  Thermal limits appear only in short Adaptive runs at 98 °C.
- **Does a supported HP profile help?** Performance gives ~18 % more GPU throughput than Adaptive in short runs and
  runs cooler. It doesn't prevent the decline.
- **Does it survive 30 minutes?** Without re-sends, no: the GPU sits at the floor from ~8 min. With the controller,
  20–25 minute GEMM runs held ~49 W and 75–81 TFLOPS. The QFN 30-minute stages are still to be run (§8.4).
- **Are there safe, verified controls?** Yes, on this machine. The HP WMI 0x4C re-send through the tuning helper
  restores the budget on Windows (verified). It is gated by the hardware/DSDT check, AC, the temperature guards,
  rate limits, verification and emergency stop. It is off and in dry run unless the user approves it.
