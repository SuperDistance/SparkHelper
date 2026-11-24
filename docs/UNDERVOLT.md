# GPU undervolting on the RTX Spark N1X (Windows on Arm)

**Verdict: on the N1X with NVIDIA driver 621.24, GPU core undervolting is not available.** The driver exposes the
core voltage and the voltage/frequency curve for *reading*. Every offset interface it reports has a closed range of
0..0, and there is no core-voltage domain. SparkHelper therefore ships the read-only capability report, voltage
telemetry and a tested (mocked) experiment harness, and **no write path**. It does not send undocumented voltage
writes to a driver that reports them as locked, and it never uses EC, physical-memory or kernel writes.

The supported lever that resembles an undervolt is the **GPU clock cap**: it keeps the GPU on a lower point of the
firmware's own curve. It trades clock for efficiency and is not an undervolt at the same clock.

## 1. Sources reviewed

| Source | What it is | Relevance to N1X |
|---|---|---|
| aufkrawall/green-curve (MIT, C++) | NVAPI V/F curve editor, NVML offsets, XBAR/MSVDD | Builds for Windows ARM64 and loads `nvapia64.dll` natively, but its README says ARM64 live tuning is not validated. On "RTX Spark / GB10" it probes each domain read-only and disables the unavailable ones |
| vuplea/simple-nvidia-undervolt (C#) | `ClkVfPoints*` curve editor plus a P-states 2.0 core base-voltage delta | Binds `nvapi64` (the x64/ARM64EC library), so it can't run natively on ARM64 |
| erfi.dev vfctl (Go) | Same curve IDs. On an RTX 5090 it found **no base-voltage entry** in P-states 2.0 | Even desktop Blackwell exposes no global core-voltage offset. Undervolting there means per-point curve offsets |
| NVIDIA RTX Spark porting guide, NVAPI | Library names: native ARM64 = `nvapia64.dll` | Lists no clock, voltage or power control functions for N1X |
| NVIDIA NVML reference | `nvmlDeviceGet/SetClockOffsets` (MHz), locked clocks, power limits; set calls need admin | No voltage API. The VF-offset calls are deprecated in favour of ClockOffsets |

No code from these projects is used in SparkHelper. Only interface facts are used: NVAPI interface IDs and struct
sizes.

## 2. Read-only capability probe (`spark undervolt probe`)

Run on the HP OmniBook X 14, BIOS F.06, driver 621.24, 23 Nov 2026. Only GET calls were made, with oversized,
zeroed buffers.

| Interface | Result | Meaning |
|---|---|---|
| NVAPI `GPU_GetArchInfo` v2 | architecture 0x1B0 | Blackwell (GB20x family ID) |
| NVAPI `GPU_GetPstates20` v3 | P0 graphics "editable", offset range **0..0 MHz**; **0 base-voltage entries** | No global core-voltage offset, and no clock offset |
| NVAPI `GPU_ClkVfPointsGetInfo` v1 | OK, 127 curve points | The V/F curve exists |
| NVAPI `GPU_ClkVfPointsGetStatus` v1 | 127 points, 450–1240 mV, 208–2548 MHz | **Curve readable** |
| NVAPI `GPU_ClkVfPointsGetControl` v1 | OK, all per-point offsets 0 | Control block readable; its writable range is the 0..0 reported elsewhere |
| NVAPI `GPU_ClientVoltRailsGetStatus` v1 | e.g. 725 mV at idle | **Core voltage telemetry works** |
| NVAPI XBAR ClkDomains GetControl | answers with schema 0x261A4 | XBAR/**MSVDD**: a separate rail, **not GPU core voltage**. Out of scope |
| NVML `nvmlDeviceGetClockOffsets` (graphics, P0) | current 0, range **0..0 MHz** | Clock/curve offset locked |
| NVML `nvmlDeviceGetGpcClkMinMaxVfOffset` | not supported | – |
| NVML `nvmlDeviceGetPowerManagementLimitConstraints` | not supported | Power limit is platform-owned (see SUSTAINED.md) |
| NVML `nvmlDeviceGetMinMaxClockOfPState` | P0 208..3003 MHz | Locked-clock range: the supported lever |

**Curve excerpt:** 450 mV @ 208 MHz, 640 @ 669, **700 @ 1774**, 765 @ 2002, 825 @ 2197, 890 @ 2340, 950 @ 2450,
1015 @ 2528, ≥ 1075 @ 2548 (flat at the top).

**Who controls the domains:** the core-voltage domain is not exposed to software at all. HP firmware and NVPCF own
the SoC power budget (SUSTAINED.md). No interface suggests HP firmware owns the GPU core voltage; the driver and GPU
firmware set it from the curve.

## 3. Measured under load (`spark undervolt watch`)

A 40 s sample during a real QFN/vLLM workload with the sustained controller live (read-only):

- **Core voltage:** 675–920 mV, 776 mV on average, at 1785 MHz on average and 47 W GPU.
- **Above the curve:** the measured voltage runs **~40–50 mV above** the curve's point for the same clock. For example,
  1995 MHz has 765 mV on the curve and 805–810 mV measured. That is the runtime margin an undervolt would remove, and
  it lines up with the −50 mV target.
- **Near the knee:** sustained clocks (1.6–1.8 GHz) sit right above the curve's knee (640 mV @ 669 MHz → 700 mV @
  1774 MHz). At the power-limited operating point the GPU already runs close to the lowest useful voltage. An
  undervolt would mainly raise clocks at the same power.

## 4. Why not implement writes anyway

- The driver itself reports offsets as locked (0..0) on both NVAPI and NVML, and reports no voltage domain. A write
  would at best be rejected or clamped. At worst it would use an undocumented path in an unexpected way on an SoC
  with shared memory, where silent compute errors are the failure mode.
- Your brief rules out raw EC, physical-memory and kernel writes, and so does SparkHelper's security model.
- The probe re-checks on every run. If a future driver opens a non-zero range or a voltage domain, it reports
  **Possible**, and the experiment harness below is ready. A write path would still need your explicit approval and
  readback validation before first use.

## 5. What SparkHelper ships

- **`spark undervolt probe [--json]`** and the **GPU voltage report…** button in Sustained performance: the report above,
  live.
- **`spark undervolt watch`:** core mV against clock, power and the curve under load.
- **Core voltage in telemetry:** a `gpu_mv` column in the sustained CSV and bench recordings, shown in the window.
- **`spark undervolt status | plan | reset`.** Reset reports stock: nothing has ever been applied.
- **Settings:** `Undervolt` in config.json. Writes not approved by default. There is **no auto-apply at startup by
  design**: driver offsets vanish on reboot or driver reset, and re-applying after a crash would defeat recovery.
- **Experiment harness** (`UndervoltExperiment`, unit-tested with a mock driver): steps 0, −12.5, −25, −37.5, −50 mV.
  - Each step must read back within ±6.25 mV, produce correct CUDA results, cause no driver reset, stay below 95 °C,
    and keep throughput within 2 % of baseline.
  - It stops at the first problem and **always restores stock**.
  - "Accepted but not applied" counts as a failure.
- **`tools/gpu_verify.py`:** a CUDA correctness check. It requires bit-identical repeated fp16 GEMMs and fp32 GEMMs
  that match a float64 CPU reference. Verified on N1X: 456 checks, max relative error 5e-5.

## 6. Recovery and rollback

Nothing is written, so there is nothing to roll back. For any future write path the recovery rules are already
implemented:

- No auto-apply at startup, so a crash or failed boot comes back at stock.
- Driver offsets are cleared by a reboot or a driver restart (`pnputil /restart-device` on the display adapter).
- `spark undervolt reset` returns to stock.

## 7. Phase 4 (QFN A/B) status

Not run: there is no undervolt configuration to compare. The closest supported experiment is the GPU clock cap under
the sustained controller (SUSTAINED.md, run 3: 1650 MHz cap gave similar TFLOPS at ~2.5 W less GPU power).
