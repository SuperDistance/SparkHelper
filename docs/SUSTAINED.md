# HP sustained performance (RTX Spark N1X)

Why the GPU on the HP OmniBook X 14 N1X runs at full power for a few minutes and then drops to about half, what
SparkHelper shows about it, and the guarded, opt-in controller that can keep the full budget.

**Short answer:** this is HP's platform power policy, not heat, and it happens on stock Windows too. After any HP
thermal-profile write, the SoC keeps its full budget for about 2 minutes. The budget then shrinks linearly for about
6 minutes until the GPU sits at about 28 W instead of about 55 W. Re-sending HP's thermal-profile command (WMI 0x4C)
restarts the budget. SparkHelper can do that from Windows through HP's own WMI interface. It does so only in an
explicitly approved Experimental mode, under guards, and the mode is off by default.

![Sustained performance window during a run at the floor](images/sustained.png)

## 1. What is verified where

| | Source | Status |
|---|---|---|
| PL1 starts at ~80 W and falls ~0.05鈥?.1 W/s to a 45 W floor; PL2 stays at 95 W; GPU falls from ~52 W to ~23 W; NVML reason 0x4 becomes 0x400 while temperatures fall | NVIDIA open-gpu-kernel-modules issue #1521 (lozzamatron, kk1987, 14鈥?6 Nov 2026). HP OmniBook X 14, BIOS F.02 and F.06, **Linux** | Reported by others (Linux) |
| Re-sending the thermal profile (even the same value) resets PL1 to ~80 W. 60 s resends let PL1 sag 3鈥? W | Same issue (lozzamatron, kk1987) | Reported by others (Linux) |
| With resends: SoC ~97 掳C, fan ~3,900/4,500 rpm, GEMM 73鈥?5 TFLOPS sustained. Panel flicker seen during a firmware cut to ~500 MHz on the default profile | Same issue | Reported by others (Linux) |
| A daemon reads PL1 from SoC memory at `0x1C238000+0x160` via `/dev/mem` every 5 s and calls STPS through a temporary SSDT when PL1 < 76 W, unless the SoC is 鈮?95 掳C | zyyangzy/spark-dashboard `extras/hp-omnibook-x14` (MIT). Audited in 搂6, no code reused | Third-party workaround (Linux) |
| **The decline happens on Windows 11 (build 28000) with the stock NVIDIA 621.24 driver and a healthy NVPCF** | This project, HP OmniBook X 14-ks000, BIOS F.06, 22鈥?3 Nov 2026 (搂2) | **Reproduced on this machine** |
| HP WMI 0x4C write 鈫?`\_SB.WMID.STPS` runs the EC mailbox sequence (0x95, value, 0x0E) on every call, even when the value doesn't change | Live DSDT (SHA-256 `1b7cdbc1c80179f7鈥, byte-identical to the analysed dump) | **Verified from firmware code** |
| A Windows WMI 0x4C write restores the budget after the decline | Indirect evidence only (搂2.3) | **Not yet verified: needs your approval (搂8)** |
| PL1/PL2 readable on Windows | Only the firmware's `\_SB.FFA0._DSM` reads the SPBM block; Windows exposes no interface for it | **Not available.** Reported as unavailable, never estimated |
| Fan RPM on Windows | No tachometer interface for applications (see FAN.md) | **Not available** |

## 2. Measurements on this machine (Windows)

All measured on AC with the 140 W adapter, NVIDIA 621.24, NVPCF 32.0.16.1679 running. Load: fp16 GEMM
(8192鲁, PyTorch in WSL) or the vLLM BetterBench QFN workload. Telemetry from NVML and the ACPI thermal zones.

### 2.1 Decline after a profile write (GPU-only GEMM, fan mode Performance)

The HP thermal profile was written at 23:42:55. GEMM ran from 23:44:42 with GPU clock caps (not limiting) of 2000,
1800, 1600 and 1400 MHz, 5 minutes each.

| Minutes after load start | GPU W | GPU MHz | TFLOPS | 0x400 share | GPU 掳C |
|---|---|---|---|---|---|
| 1 | 57.1 | 1756 | 83.6 | 0 % | 82 |
| 2 | 51.7 | 1656 | 81.1 | 0 % | 82 |
| 3 | 46.5 | 1546 | 72.1 | 0 % | 80 |
| 4 | 41.1 | 1393 | 64.6 | 0 % | 78 |
| 5 | 36.2 | 1220 | 58.7 | 5 % | 74 |
| 6 | 31.2 | 1122 | 53.7 | 89 % | 71 |
| 7鈥?0 | 27.4鈥?7.8 | ~1040 | 48.6鈥?0.9 | 100 % | 62鈥?4 |

The decline is about 5 W/min of GPU power (~0.09 W/s), the same rate as the Linux PL1 reports. The temperature
*falls* throughout, so it is not thermal throttling. Clock caps of 1400鈥?000 MHz don't change the floor, so this is a
power budget, not a voltage or clock limit. Replay: `spark sustained replay` classifies this run as about 24 %
PolicyDecline and 70 % PlatformLimit.

### 2.2 The same with HP's default mode (vLLM QFN benchmark, Windows defaults)

Fan mode Adaptive was written at 22:46:48 by Restore. The QFN BetterBench run used the GPU from 22:47.

- 22:47鈥?2:55: GPU 2.0鈥?.4 GHz at up to 54.7 W, 80鈥?4 掳C.
- About 22:48鈥?2:57: decline.
- From 22:57: GPU 22鈥?0 W at P4 1.2鈥?.6 GHz, 61鈥?3 掳C, 0x400 in 617 of 996 busy samples.

**The Performance fan mode does not cause the decline.**

### 2.3 Fan modes over short runs, and indirect evidence that writes reset the budget

These were 60 s CPU+GPU loads with 2 min cooldowns. The fan mode was really applied each time (helper log).

| Fan mode | GPU W | TFLOPS | Measured SoC W | Max SoC 掳C |
|---|---|---|---|---|
| Performance (2 runs) | 46鈥?8 | 69鈥?3 | 59鈥?3 | 86鈥?4 |
| Adaptive (Windows default, 2 runs) | 39鈥?0 | 59鈥?1 | 57 | 98, short P8 drops |
| Balanced | 46 | 72 | 60 | 83 |

The two passes give **indirect** evidence of the reset. In this pass the profile was written before every run, and
power stayed at 57鈥?3 W for 16 minutes. In an earlier pass the helper skipped the write ("already active") and power
fell from 52 W to 32 W over 12 minutes. The cooldowns also differed (30 s vs 120 s), so this suggests the reset works
on Windows but does not prove it. 搂8 lists the direct test.

### 2.4 What this means for "~50 W GPU"

The NVIDIA issue reports PL1 = 80 W with the GPU at ~50鈥?3 W while the CPU uses part of the budget. A steady ~50 W GPU
reading with reason 0x4 (SwPowerCap) is therefore **normal SoC power sharing at the full budget**, and SparkHelper
classifies it as such and never acts on it. The problem state is GPU 鈮?23鈥?8 W with reason 0x400 while the SoC cools.

## 3. The HP STPS mechanism

```
Windows user mode (admin)
  root\wmi:hpqBIntM.hpqBIOSInt0(Sign "SECU", Command 2, CommandType 0x4C, Data[0] = profile)
    鈫?Windows ACPI-WMI mapper (wmiacpi) 鈫?\_SB.WMID.WMAA 鈫?CMDT 0x4C write
      鈫?\_SB.WMID.STPS
          if value != WTPS: WTPS = value; Notify(WMPS, 0x80)        (change notification only)
          FF-A EC mailbox (service 884a63a0-鈥?: read 0x601; if 0xFA or 0:
            0x602 = 0x95  (sub-command: thermal profile)
            0x603 = EC value (WMI 0鈫?, 1鈫?, 2鈫?, 3鈫?, 4鈫?, 5鈫?)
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

On Linux, issue #1521 suspects an NVPCF version mismatch (the HP firmware answers only revision 0x300). On Windows the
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
| GPU W, MHz, utilisation, 掳C, P-state, clock-event reasons | NVML |
| CPU W | Windows EMI rail or NVIDIA FrameView |
| SoC 掳C | ACPI thermal zone `TSOC` (firmware PTJK) |
| PL1, PL2, fan RPM | **Unavailable**, with the reason |

"Measured SoC power" is CPU + GPU + NPU from their meters: **consumption, not the limit**.

### Classification (`ThrottleClassifier`)

It works on a 2-minute window of busy samples:

- **Idle**
- **Unconstrained**
- **Normal power sharing** (0x4, steady)
- **Policy decline in progress**: busy, GPU power falling 鈮?0.03 W/s for 鈮?60 s, SoC not heating
- **Platform limit**: 0x400 in 鈮?60 % of busy samples, not hot. Labelled as inferred, because PL1 isn't readable
- **Thermal**: SoC 鈮?95 掳C, or NVML thermal bits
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

States: `DISABLED 鈫?MONITORING 鈫?ARMED 鈫?RECOVERING 鈫?COOLDOWN`, plus `THERMAL HOLD` and `FAULT`.

It writes only when all of these hold:

- Experimental mode, approved, dry run off.
- Hardware validated: HP OmniBook X 14-ks, board 8F22, Arm64, the `hpqBIntM` interface present, BIOS F.06 **and** the
  DSDT SHA-256 above. Any other BIOS or ACPI code stays monitor-only.
- AC confirmed (unknown counts as no). On battery: no writes.
- SoC temperature present and plausible. Missing or stale telemetry means no writes, and a gap of more than 3 sample
  intervals forces revalidation.
- No thermal hold: writes stop at 鈮?92 掳C and resume only after 60 s below 85 掳C. A warning appears at 88 掳C.
- Decline or platform-limit signature held for 20 s, judged only on samples after the previous write.
- 鈮?60 s since the last write (configurable 30鈥?00 s) and 鈮?30 writes per hour.

Each write is **verified** in telemetry over 20 s. It counts as a success when GPU power rises by at least
max(5 W, 15 %), or when 0x400 drops from 鈮?60 % to 鈮?20 %. If the GPU went idle during verification, the result is
inconclusive and isn't counted. Three consecutive failures put the controller in **FAULT**, and it waits for
acknowledgement. After sleep or resume, any in-flight verification is dropped and the controller revalidates for 60 s.

All thresholds are clamped to validated ranges when loaded, so editing config.json cannot remove a guard. These are
application safeguards, not HP specifications. The firmware's own thermal protection (including `_HOT`/`_CRT`) stays
in charge.

### Privilege split

The tray app and CLI run unelevated. A write is a request: `%APPDATA%\SparkHelper\sustained-request.json` plus a
trigger of the existing tuning-helper task. The elevated helper (`ReassertGate.HandlePending`) re-checks every guard
itself, including the request's age (鈮?90 s), mode, approval, dry run, hardware/DSDT, AC, Restore state, Cool/Quiet
and its own rate limit. It re-sends **only** the active profile's fan-mode value and records the result in
`helper-state.json`. A forged request cannot choose the value or skip a guard.

There is no network interface, no kernel driver, no physical-memory access, and no raw EC access from SparkHelper.

### Recording

- `%APPDATA%\SparkHelper\sustained\telemetry-YYYYMMDD.csv`: written while the GPU is busy or the controller is active.
  Empty field = unavailable.
- `events-YYYYMMDD.jsonl`: state changes, warnings, writes, dry-run decisions, recoveries, failures.
- `diagnostics-*.json`: from Export.

## 6. Audit of the Linux workaround (reference only, no code reused)

This is zyyangzy/spark-dashboard `extras/hp-omnibook-x14` (MIT, 漏 2026 zyyangzy).

- `spark-pl1d` (Python, root) mmaps `/dev/mem` at `0x1C238000` and reads PL1, PL2, PTJK and PGPU every 5 s.
- When PL1 is below 76 W it loads `spark-tps.aml` through configfs. That file is its own copy of the STPS mailbox
  sequence and always sends EC value 0 (Performance).
- The temperature guard is SoC 鈮?95 掳C, with no hysteresis.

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
(Tuning & settings 鈥?Install helper, one UAC prompt), because the re-send runs in the helper.

### Look

- **Tray 鈥?Sustained performance鈥?*, or Tuning & settings 鈥?Sustained performance鈥?- `spark sustained status`
- `spark sustained watch` (console controller and log)

### Experimental mode

1. `spark sustained mode experimental`, or the Experimental button. It starts in dry run: decisions are logged and
   drawn on the chart, and nothing is written.
2. Approve: the **Approve鈥?* button, or `spark sustained approve --i-understand`.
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

### Benchmarks

```
spark sustained bench --label baseline-gemm --minutes 30 --gemm
spark sustained bench --label qfn-c1-8k --minutes 30 --cmd "<your QFN benchmark command>"
spark sustained bench --label qfn-epp80 --minutes 30 --cmd "..." --epp 80     (EPP A/B; restored afterwards)
spark sustained compare <summary-a.json> <summary-b.json>
```

The harness records telemetry every 2 s and reports these checkpoints: start, 2, 5, 10, 15, 20 and 30 min, plus end.
Each has GPU W, MHz, measured SoC W, SoC/GPU 掳C, 0x400 share and TFLOPS (GEMM), along with the time spent in each
class. Tokens/s come from the benchmark tool itself. Use accepted output tokens (the BetterBench/vLLM counters), not
MTP draft tokens.

Keep these fixed across stages: checkpoint, quantisation, MTP setting, engine commit, prompts, context, output tokens,
warm-up and prompt-cache state. Also record the time of the last profile write before each run (`spark sustained
status` shows the last re-send). A run that starts within ~8 minutes of a profile write gets part of the budget for
free.

## 8. Experiments that need your approval (not run)

1. **Direct reset test (5 min of GPU time, one write).** Run GEMM until the floor (~10 min after the last write), then
   re-send the active profile once. Expected, if the Linux finding holds: GPU back to ~55 W and 0x400 clears within
   seconds. This is the experiment that turns "suggested" into "verified".
2. **Controller run, 30 min, live.** GEMM with Experimental mode live, compared with a 30 min baseline (dry run).
3. **QFN stages A/B/C, 30 min each.** A = original settings, B = OEM Performance, C = Experimental live. Workloads:
   C1 decode 8K/32K, C2/C4 aggregate decode, cold prefill 8K/32K, mixed. Needs the GPU free from the Basalt session.
4. **CPU EPP A/B** (`--epp 80` vs default) on QFN. On MSI, leoank measured +8 W GPU budget at EPP 255 under a pinned
   80 W PL1. Whether it helps CPU-assisted MoE decode has to be measured, not assumed.

Expect the SoC to run near the firmware's limits (~95 掳C) and the fans to stay loud while the budget is held. The
community saw 97鈥?8 掳C and one report of display flicker during a firmware cut on the default profile. The controller
stops writing at 92 掳C, but the firmware decides the actual temperatures.

## 9. Answers to the questions

- **Is the HP at its maximum supported PL1?** Only for about the first 2 minutes after a profile write. PL1 itself
  can't be read on Windows. The GPU's behaviour matches the Linux PL1 decline exactly.
- **Why only ~50 W GPU?** At full budget, ~50鈥?7 W is the GPU's normal share (reason 0x4). The real loss is the floor
  at ~23鈥?8 W.
- **Does Windows reduce PL1 over time?** Yes, on this machine. It's reproduced with both the Performance and Adaptive
  fan modes, on both GEMM and QFN.
- **Is NVPCF working?** Yes: device OK, driver running and signed.
- **Power policy, heat or compute?** Policy. Temperatures fall during the decline, and caps don't change the floor.
  Thermal limits appear only in short Adaptive runs at 98 掳C.
- **Does a supported HP profile help?** Performance gives ~18 % more GPU throughput than Adaptive in short runs and
  runs cooler. It doesn't prevent the decline.
- **Does it survive 30 minutes?** Not without re-sends. Unverified with them (搂8.2, 搂8.3).
- **Are there safe, verified controls?** HP's WMI 0x4C is a verified Windows path to STPS. Its effect on the budget
  under Windows is the remaining unverified step (搂8.1). Until then the controller ships in dry run.
