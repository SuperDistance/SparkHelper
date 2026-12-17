# Power budget: holding total draw under a target (design, not implemented)

**Status: design only, recorded 2026-12-16. Nothing here is built.** The budget would be a new loop that changes
hardware settings by itself. It would be opt-in (off by default), and it would start with a dry-run stage that logs
its decisions before it writes anything.

**In one paragraph:** the RTX Spark N1X has no native watt or TDP limit. The only official GPU control is a clock
lock. A power budget can still be built as a slow closed loop: read the laptop's total draw, and step the GPU clock
cap down or up to hold it near a target. It would not make work cheaper per token or per frame. It would keep the
laptop within what the charger delivers, within a heat and noise level, or within a battery runtime.

## 1. What it is for, and what it is not for

| Goal | Why a watt target helps |
|---|---|
| Stay within the charger on AC | Above the charger's output the battery drains while plugged in, and on the test laptop the charger cut out under load. A budget addresses the cause; the charger pause (off by default since 0.3.2) only stopped re-sends. |
| Heat and noise | "At most 45 W" is easier to choose than a clock in MHz. |
| Predictable battery runtime | A target in watts is a runtime: 40 W on a 79.6 Wh pack is about 2 hours. |

Not a goal: efficiency. Section 3 shows why a cap does not lower the energy per token.

## 2. There is no native limit

Checked read-only on the HP OmniBook X 14-ks000, NVIDIA driver 621.24, on 2026-12-16 (and before on 2026-11-21,
[Research](RESEARCH.md#tuning-power-limit-undervolt-tdp-driver-62124-2026-11-21)):

| Interface | Result on the N1X |
|---|---|
| `nvidia-smi -pl` (NVML power limit) | Not supported: current, default, minimum and maximum limit are all N/A |
| `nvidia-smi power-profiles` (workload power profiles) | "not supported on this device" |
| `nvidia-smi -gtt` (GPU target temperature) | Minimum and maximum are N/A |
| NVAPI clock offsets and voltage | Offset range 0..0, no voltage domain |
| HP BIOS settings (128) | No TDP, power-limit or performance-mode setting |
| PL1 / PL2 | Owned by HP firmware; not readable on Windows |
| **`nvidia-smi -lgc min,max` (NVML locked clocks)** | **Works** (administrator); `-rgc` resets |

The N1X is one SoC: CPU and GPU share a platform budget that the firmware hands to the chip, and the driver locks
power, voltage and offsets. What does work, and what a budget can use:

| Control | Unit | Speed | Rights |
|---|---|---|---|
| GPU clock cap (NVML locked clocks, already SparkHelper's GPU cap) | MHz | About 9 s per helper run (8.8 and 9.3 s in the helper's log on 2026-12-16); the first call after the GPU power-gated on battery can block about 40 s | Elevated helper |
| CPU maximum frequency and energy preference (Windows) | MHz, % | Immediate | None |
| HP firmware thermal preset | One of a few presets | The same helper run | Elevated helper |

`spark tune` re-checks the capabilities on every run. If a later driver opens a power limit, that replaces this
design.

## 3. What the measurements say

All on the test laptop, on battery, 2026-12-13. Details:
[Profiles on battery](RESEARCH.md#profiles-on-battery-2026-12-13) and
[Where the unmetered watts go](RESEARCH.md#where-the-unmetered-watts-go-2026-12-13).

| LLM generation | GPU cap | Tokens/s | System W | Tokens per Wh |
|---|---|---|---|---|
| Performance | none (ran at about 1450 MHz) | 111.8 | 64.3 | 6,260 |
| Efficient | 1500 MHz | 113.5 | 64.2 | 6,360 |
| Battery Saver | 900 MHz | 76.1 | 45.7 | 6,000 |

- **Memory energy is paid per byte, not per second.** Generation reads about 1.7 GB of memory per token, and memory
  traffic costs roughly 0.10 to 0.15 W per GB/s. That is about 0.2 J of the 0.57 J a token costs in total, and it is
  the same in every profile.
- **A cap trades speed for watts.** From no cap to 900 MHz the draw fell by 29 % and the speed by 32 %. Tokens per Wh
  stayed within 6 %, and the capped profile was the worst of the three, because the resting draw (about 9 to 14 W) is
  spread over fewer tokens.
- **The clock cap does move total draw.** Over two weeks of battery telemetry with the GPU busy, the median unmetered
  part was 32 W at 700 to 1000 MHz, 43 W at 1300 to 1550 MHz and about 51 W above 1550 MHz. So the actuator has a
  range of roughly 20 W for memory-heavy work, on top of the GPU rail's own change.
- **Above the memory bus's limit the clock is wasted.** In `spark load gpumem` the traffic stayed at 223 to 238 GB/s
  while the clock fell from 1960 to 1450 MHz; the GPU rail fell by 5 W and system draw by about 6 W. Where that knee
  lies below 1450 MHz has not been measured (section 7).

## 4. Design

### 4.1 Signals

| Power source | Signal | What it means |
|---|---|---|
| Battery | System draw: the battery's discharge rate, every 2 s | The whole laptop. This is the controlled value. |
| AC | Battery discharge while plugged in | The laptop draws more than the charger delivers. Measured, needs no charger rating. |
| AC | Charge rate | Headroom, when it stays high. |
| AC | CPU + GPU + NPU rails | Part of the total only. What the rest draws cannot be derived from them (section 5). Not used for control. |

On AC nothing measures the total, and no interface for the charger's rating was found. So the AC rule does not use
a number at all: it reacts to the battery helping out.

### 4.2 Actuator

The GPU clock cap, in 100 MHz steps, written through the tuning helper as today. Bounds:

- Ceiling: the profile's own GPU cap (or none). The budget never raises the clock above what the profile allows.
- Floor: 700 MHz for now, the low end of the range the telemetry covers. The calibration sweep sets the final value.

The CPU maximum frequency is a second actuator for loads that are CPU-heavy (`load cpu` drew 38 W with the GPU idle).
It is immediate and needs no elevation. It stays out of the first version: one actuator is easier to judge.

### 4.3 Control rule

A step controller with a dead band, because the actuator is slow and coarse.

- Decide at most every 30 s, on the median of the last 20 s. A helper call takes about 9 s, so anything faster would
  act on readings from before the previous step.
- On battery: above target + 3 W, step the cap down. Below target - 6 W with the cap under its ceiling, step up.
- On AC: battery discharging at 1 W or more for 10 s, step down. No discharge and at least 10 W of charging for
  2 minutes, step up.
- At most 30 writes per hour, the same limit as sustained-performance re-sends.
- No decision while a helper call is in flight, for 60 s after resume from sleep, or while a load test runs.

This suits steady loads (LLM generation, games, rendering). It cannot follow bursts shorter than a minute, and it
should not try to.

### 4.4 Settings and interface

- Per profile: `powerBudgetAcMode` (`off` or `charger`: the AC rule above) and `powerBudgetDcW` (0 = off, else 20 to
  100 W). Both off by default.
- `spark budget status` shows the target, the measured value, the cap in effect and the last decision.
- Dashboard: the System draw card shows the target next to the reading when a budget is active. Events go to the
  existing sustained event log; the telemetry CSV gets a column for the cap in effect.

### 4.5 Working with sustained performance

Both loops change GPU power, in opposite directions: a re-send of the firmware preset raises the GPU's budget by
30 to 40 W within seconds.

- The budget owns the clock cap. Sustained performance already takes the cap into account when it classifies a
  limit, and must take the budget's cap the same way.
- A drop in GPU power that follows a budget step is not a firmware decline. Decline detection restarts its
  reference after each budget step, as it does after a re-send.
- While the AC rule is stepping down (the battery is helping out), re-sends wait. This is the one place where the
  old charger pause comes back, now tied to a measured condition and to a loop that removes the condition.

### 4.6 Safety

- It only lowers the clock within the profile's range; it adds no new kind of hardware write. The call is the same
  NVML locked-clocks call the profiles use, time-boxed in the helper as today.
- Thermal and battery-temperature holds are unchanged and come first.
- Leaving the profile, **Restore Windows defaults** and **Exit** put the profile's own cap back.
- An unreadable battery or a stale reading means no decision.

## 5. Estimating memory power (display only)

Memory has no power sensor. What the measurements allow:

- **On battery:** memory traffic in GB/s is about (unmetered W - resting level) / 0.12, with a resting level of 9 to
  14 W. This could be shown next to the unmetered watts as "about N GB/s of memory traffic". It must be labelled as an
  estimate: the coefficient is an order of magnitude (0.10 to 0.15 W per GB/s from three runs), and the resting level
  changes with screen brightness and background load.
- **On AC:** there is nothing to derive it from, and no reliable signature in the rails was found. In one run a
  memory-only GPU load used half the rail watts of a compute load (17 W at 1778 MHz against 34 W at 1994 MHz). But
  LLM generation, which is memory-heavy, read 20 W at about 1450 MHz, the same as the compute-only shader at that
  clock (19 W at 1441 MHz). So today's AC display, CPU + GPU + NPU with a note that the rest is not measured, stays
  as it is until a signal is found (section 7).

The estimate is not good enough to control on.

A profile tuned to memory bandwidth is not planned. The only gain it could bring is stopping the clock at the memory
bus's knee. On battery the firmware already runs these loads at about 1450 MHz, and whether the knee lies lower has
not been measured.

## 6. Stages

1. **Calibration measurement.** One load, five GPU caps on battery, system draw and throughput at each (section 7).
2. **Dry run.** The loop runs and logs "would set the cap to N MHz"; it writes nothing. A day or two of normal use
   shows whether the decisions are steady or whether they hunt.
3. **Writes, opt-in.** Off by default, per profile, behind the same approval step as Experimental sustained
   performance.
4. **Memory-traffic estimate on battery** (section 5), independent of the loop. An AC estimate only if a signal is found.

## 7. Open questions

| Question | How to answer it |
|---|---|
| How many watts does 100 MHz move, per kind of load? | Sweep 900, 1100, 1300, 1500 MHz and no cap under LLM generation and under a game, on battery above 60 % charge. About 20 minutes per load. |
| Where is the knee below 1450 MHz for memory-bound work? | The same sweep with `spark load gpumem`. |
| Is a 30 s step fast enough to stop a charger cut-out? | Unknown. On 2026-11-27 the charger cut out within 20 s of a re-send. The dry run on AC will show how early the discharge signal appears. |
| Does the loop hunt between two steps? | The dry-run log. If it does, widen the dead band or lengthen the hold. |
| Is there a signal for memory-heavy work on AC? | Compare the rails, GPU utilisation and clock-event reasons between `load gpu`, `load gpumem` and LLM generation at the same clock cap. Until one separates them, no AC estimate. |
| Is the CPU actuator needed? | Dry run under a CPU-heavy load with the GPU idle. |
| What does the charger deliver? | No interface found. On 2026-12-13 charge rate plus system draw topped out near 100 W in telemetry on the test laptop; that is an inference, not a rating. |
