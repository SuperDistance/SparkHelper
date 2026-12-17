# Research notes

Findings from the HP OmniBook X 14-ks000 (BIOS F.05, later F.06, NVIDIA driver 617.21 → 621.24, Windows 11 Home 28000, ARM64).

## 1. What the hardware exposes (no admin)

| Interface | Result |
|---|---|
| CPU topology (`GetSystemCpuSetInformation`) | 20 logical CPUs: 10 P (Cortex-X925, mask `0xF83E0`) / 10 E (Cortex-A725, mask `0x07C1F`), interleaved — matches NVIDIA porting guide |
| PDH `Processor Information` | per-core utility, frequency, % performance |
| PDH `Energy Meter(*)` (EMI) | **no instances** — unlike Snapdragon X, no CPU/SoC rails are published to Windows |
| PDH `Power Meter(_Total)` | exists, ~14–40 W, noisy and not correlated with load → treated as unreliable |
| PDH `Thermal Zone Information` | `\_TZ.TSOC` (SoC) and `\_TZ.TZ01`, readable without admin |
| Battery (`CallNtPowerInformation(SystemBatteryState)`) | `Rate` in mW; exact whole-system draw while discharging |
| NVML (`nvml.dll`, ARM64) | GPU + NPU handles. Power (`NVML_FI_DEV_POWER_INSTANT`=186 for the NPU), temp, clocks, P-state, clock-event reasons. Power limits, module power and fan: `NotSupported` |
| NVML clock-event bit `0x400` | not in public headers; set whenever `nvidia-smi` prints "Reliability: Active" |
| DXGI `IDXGIAdapter3` | dedicated = carve-out (62.5 GiB), shared = 47.9 GiB, local budget ≈ 109.7 GiB |
| Power overlays (`PowerSetActiveOverlayScheme`) | work; **ignored while Energy Saver is on** (`EnergySaverState=1`) |
| HP BIOS WMI (`root\HP\InstrumentedBIOS`, `root\wmi hpCpsPub*`, `hpqBIntM`) | present, **access denied without admin**. Explored later with an elevated helper: the thermal-profile command (`0x4C`) is what the HP thermal presets send, see [Fan control](FAN.md) |
| NVIDIA app MCP (`127.0.0.1:13508/mcp`, advertised in `%LOCALAPPDATA%\NVIDIA Corporation\NVIDIA App\McpServer\server.json`) | 12 tools: overlay, games, driver, game presets, Battery Boost / Whisper Mode. No memory, fan or power tools |

### ARM64 gotcha

`PowerSetActiveOverlayScheme` takes the GUID **by pointer**. G-Helper declares it by value; that only works on x64
(16-byte structs are passed via hidden pointer there). On ARM64 the by-value form crashes with `0xC0000005`.

## 2. Unified memory

* Installed 128 GiB → GPU carve-out 62.5 GiB (64000 MiB) + OS-visible 63.9 GiB + ~1.6 GiB firmware reserved.
* NVIDIA rule (porting guide, *Unified Memory Architecture*): shared = (post-carve-out − 16 GB) clamped to 50–80 %.
  "Post-carve-out" is the **OS-visible** RAM: 63.9 − 16 = 47.9 GiB, exactly what DXGI reports.
* The carve-out is user-adjustable only in the NVIDIA app (System — Advanced — GPU Memory Allocation, "{{step}} GB increments", applied on restart, with a Shared/Dedicated utilization preference). StorageReview reports up to 96 GB GPU on 128 GB units.

### How the NVIDIA app does it (for a future bridge)

The NVIDIA app UI (Angular, CEF) calls native plugins through `nvAppBridgeService.executeWithPluginStatusTelemetry`.
The command map in `www\main.*.js` routes, among 911 commands:

| Command | system / module / method |
|---|---|
| IsGpuMemoryAllocationSupported | CrimsonNative / NvCplDisplayPlugin / IsGpuMemoryAllocationSupported |
| GetGpuMemoryAllocationInfo | — / GetGpuMemoryAllocationInfo → `{ gpuMemoryAllocationInfo }` |
| SetGpuMemoryAllocation | — / SetGpuMemoryAllocation `{ allocation, restartSystemNow }` → `{ writeSucceeded, errorCode (None/AuthDenied/RestartRejected), restartInitiated }` |
| RestoreGpuMemoryAllocation | — / RestoreGpuMemoryAllocation `{ restartSystemNow }` |
| SetIntelligentCarveout | — / SetIntelligentCarveout |
| Live System-tab stats | CrimsonNative / NvPerfMon / RegisterPerfStatsNotifications, EnablePerfStatsNotification |
| Fan | CrimsonNative / NvOc / GetFanSettings, OverClockingNvc / SetFanSettings |
| Perf / OC | NvOc / GetPerfProfiles, GetManualOCLimits; OverClockingNvc / SetPerfProfile, SetManualOCLimits; NvCplPlugin / GetDynamicBoost |

The plugin (`CEF\plugins\Base\NvCplDisplayPlugin.dll`) runs **inside `NVIDIA App.exe`** and is invoked from the page via CEF's
message router:

```js
window.cefQuery({ request: JSON.stringify({ command: "QUERY_IPC_EXTENSION_MESSAGE", system: "CrimsonNative",
                  module: "NvCplDisplayPlugin", method: "GetGpuMemoryAllocationInfo", payload: {} }),
                  persistent: false, onSuccess, onFailure })
// responses: JSON string, sometimes wrapped as { reference_uniqueid, method, payload }
```

The plugin embeds its JSON schema. `GpuMemoryAllocationInfo` (all MiB): `currentAllocation` (requested, stored in firmware),
`activeAllocation` (in effect), `minAllocation` / `stepAllocation` (firmware-provided), `maxAllocation` / `defaultAllocation`
(NDUP SKU fallback), `restoreAvailable`, `restorePending`, `totalSystemMemoryGB`, `intelligentCarveoutSupported`,
`currentIntelligentCarveoutEnabled`, `activeIntelligentCarveoutEnabled`.

Writes are performed by an elevated helper launched with `ShellExecuteEx(runas)`:
`CEF\NvidiaAppPermissionOc\NVIDIA App Permission.exe` (NVIDIA-signed, shared with overclocking; undocumented argument format).

### Bridge attempts (2026-11-21)

| Route | Result |
|---|---|
| MCP server | No memory / fan / perf-stats tools (fixed tool set compiled into `McpServerPlugin.dll`). |
| CEF DevTools via `overrides.json` switches | Not applied — the switches never reach the CEF command line. Reverted from backup. |
| CEF DevTools via `--remote-debugging-port=… --remote-debugging-address=127.0.0.1` | Flag reaches the browser process, **no port opens**: NVIDIA's CEF build disables remote debugging. Not pursued further (would mean defeating a vendor hardening). |
| Calling `NVIDIA App Permission.exe` directly | Rejected: undocumented elevated helper that writes firmware; would skip the plugin's validation. |
| Loading plugin DLLs / private NVAPI / D3DKMT escapes | Rejected: private ABI, bypasses NVIDIA's checks. |
| **NVIDIA app `console.log`** | ✅ Read-only. The UI logs `"GPU Memory Allocation info received"` + the full info object whenever System — Advanced loads. `NvAppAllocationLog` parses the newest entry (min/max/step, active vs requested, restart pending, Intelligent Carveout). |

Conclusion: reading is solved (DXGI for the live split, console.log for firmware limits). **Changing** the split stays in the
NVIDIA app until NVIDIA exposes it through a supported interface (e.g. an MCP tool). Same for NvPerfMon CPU power and NvOc fan.

### CPU power telemetry follow-up

The HP OmniBook X N1X with BIOS F.05 and NVIDIA driver 621.24 exposed zero PnP interfaces for the Windows Energy Meter Interface. The NVIDIA FrameView 1.9.12728 SDK accepted the published CPU power metric in a test client built against its public ARM64 SDK library. Both metric-enabling API variants returned GPU samples while CPU power and utilization produced zero samples. The NVIDIA ACPI telemetry WMI method failed even with elevation. SparkHelper displays CPU watts when a recognized Windows EMI rail supplies them, with the rail scope shown as CPU package or CPU cores. [Windows Energy Meter Interface](https://learn.microsoft.com/en-us/windows-hardware/drivers/powermeter/energy-meter-interface) · [NVIDIA FrameView](https://www.nvidia.com/en-us/geforce/technologies/frameview/)

**Update 2026-11-22: FrameView works and is now the primary source.** The driver installs the signed SDK as `System32\FvSDK_arm64.dll`. The DLL has one export, `fv_QueryInterface(index)`, which returns the functions of the public `FvSDK.h` in the order that NVIDIA's static loader uses: 0 CreateSession, 1 DestroySession, 2 EnableMetrics, 3 SampleData, 4 ReadData, 5 StartSession, 6 StopSession, 7 init, 8 deinit. With `eCPUPwr` enabled, an unelevated process receives about 2 `CPUPwr_v1` samples per second after roughly 2 s. They carry `mECorePwr` and `mPCorePwr` (for example P 13.5 W / E 0.2 W at light load) and no NVIDIA app window is needed. Some samples are all zero or repeat a timestamp; SparkHelper skips them. `StartSession` returns `0x14` (session in progress) and the session still works. An open session starts the demand-start `FvSvc` service and its helpers (FvContainer, PresentMon, nvrla): about 160 MB and under 1 % of one core. SparkHelper therefore opens a session only while it shows or logs CPU watts. If a client exits without closing its session, the service keeps running and a standard user cannot stop it. The earlier zero-sample result is superseded.

The NVIDIA app's **System → Performance** page receives a separate `cpuPower` field from `NvPerfMon`. Windows UI Automation exposed the tile as `CPU Power 8.924 Watts` on the HP. The same page later reported N/A for both CPU and GPU statistics. SparkHelper can read the tile with its existing NVIDIA app install and labels the source in the UI and logs. It withholds the first value until the tile changes and expires readings after 12 seconds without a change. The NVIDIA app must be running with Performance open and unminimized. [Windows UI Automation](https://learn.microsoft.com/en-us/dotnet/framework/ui-automation/ui-automation-overview)

### HP firmware inventory (elevated, read-only, 2026-11-21)

* `HP_BIOSSetting` (documented HP InstrumentedBIOS WMI): 128 settings. **No** UMA / graphics memory / carve-out,
  thermal profile, performance mode or power-limit setting. Relevant writable ones: **Fan Always On** (Disable/Enable),
  **Adaptive Battery Extender**, **Battery Health Manager**, Power on when Lid is opened, Keyboard Backlight Timeout.
* `hpqBIntM` (GUID 5FB7F034-…, the interface Linux `hp-wmi` uses for thermal profiles on x86 HP laptops): class present,
  READ query 0x4C did not return an instance/data on this ARM64 BIOS. **Correction 2026-11-22:** called through
  `hpqBIOSInt4` with Sign `SECU`, Command 1, CommandType 0x4C, Size 4 it returns rc 0 and the current profile (5 =
  adaptive); Command 2 via `hpqBIOSInt0` writes it. The DSDT handler (`\_SB.WMID.STPS`) writes EC register 0x95 over FF-A
  (EC mailbox 0x0E). This is the working fan lever, see [FAN.md](FAN.md).
* `hpCpsPubGetSetCommand` (GUID 928b5a30-…, HP "CPS"): string-command interface `Get/SetCommand(SignIn, Command)`.
  Command names are not documented and no readable HP component on the machine references it. Not probed by guessing.
* ACPI thermal zones: TZ01 (critical 105 °C) and TSOC.

Consequences: the RAM/VRAM split has no BIOS or OEM interface — only NVIDIA's firmware path (elevated helper). There is no
software TDP / power-limit control exposed by HP or NVIDIA on this model.

## 3. Measured power (on battery, fuel gauge)

| Phase | System W |
|---|---|
| Idle | 13–21 |
| 20-thread CPU load | ~71 (≈ +50 W over idle) |
| GPU matmul load (PyTorch, WSL) | ~66 |
| CPU + GPU together | ~64 — shared SoC budget/cap ≈ 65 W on battery |

GPU alone (NVML) peaks ~18 W under PyTorch matmul at ~810 MHz; FP16 18.7 TFLOPS, BF16 21.1 TFLOPS, FP32 4.0 TFLOPS.
**That run was under Windows Energy Saver** (power mode pinned to Efficiency) — see below.
`spark powertest` automates the CPU part per cluster (E / P / all).

### Mode comparison on AC (`spark perftest`, 2026-11-21)

Energy Saver off, each phase starts below 60 °C, 30 s sustained, FP16 8192² matmul in WSL for GPU load.

| Mode | Phase | CPU Mit/s | GPU TFLOPS | GPU W | GPU MHz | Max SoC °C | GPU limit |
|---|---|---|---|---|---|---|---|
| Turbo | CPU | 644 | – | – | – | 98 | – |
| Turbo | GPU | – | 59.0 | 38.2 | 1450 | 81 | SwPowerCap |
| Turbo | both | 304 | 40.8 | 25.7 | 959 | 80 | SwPowerCap |
| Balanced | CPU | 624 | – | – | – | 98 | – |
| Balanced | GPU | – | 46.9 | 30.1 | 1066 | 86 | – |
| Balanced | both | 307 | 37.4 | 22.9 | 891 | 80 | – |

* Turbo vs Balanced: **GPU +26 %** sustained (GPU-only), +9 % combined; CPU +3 %.
* Short bursts go much higher: a 10 s GPU phase reached **84 TFLOPS at ~71 W / 1962 MHz** before `SwPowerCap`/`SwThermal`
  pulled it to ~38 W sustained — a time-limited boost budget enforced by firmware.
* CPU-only load is **thermally** limited (SoC 98 °C); GPU-only load is **power** limited (`SwPowerCap`, 81 °C).
  Combined load halves CPU throughput: CPU and GPU share one SoC budget.
* Energy Saver / Efficiency cost ~3–4× GPU throughput (18.7 vs 59 TFLOPS sustained).

### Tuning: power limit, undervolt, TDP (driver 621.24, 2026-11-21)

Vendor-neutral interfaces only (NVML, NVAPI, Windows CPPC) so SparkHelper works on any RTX Spark laptop.

| Interface | Call | Result on N1X |
|---|---|---|
| NVML | `GetPowerManagementLimitConstraints`, `…DefaultLimit`, `…Mode` | NOT_SUPPORTED |
| NVML | `GetGpcClkMinMaxVfOffset`, `GetMemClkMinMaxVfOffset`, `GetGpcClkVfOffset` | NOT_SUPPORTED |
| NVML | application clocks, auto-boost, supported clock lists | NOT_SUPPORTED |
| NVML | `GetMinMaxClockOfPState` | P0 208–3003 MHz, P8 208–2125 MHz |
| NVML | `SetGpuLockedClocks` / `nvidia-smi -lgc` (admin) | **works**; `-rgc` resets |
| NVAPI (`nvapia64.dll`, ARM64) | `GPU_GetPstates20` v3 | P0 graphics `editable=1` but **offset range 0..0 kHz**; P4/P8 not editable; **0 voltage domains** |
| Windows CPPC | `PROCFREQMAX`/`PROCFREQMAX1` (MHz), `PERFEPP`/`PERFEPP1` (%), autonomous mode on | **work, no admin** |

* NVML is not outdated (it ships with the driver, 621.24 / CUDA 13.5). Offsets, voltage and power limits are
  **locked by driver policy** for this SoC; the firmware owns the shared CPU+GPU budget. `spark tune` re-checks this every
  run, so if a future driver opens a non-zero offset range the capability is detected.
* A watt limit can only be built indirectly, as a slow loop on the clock cap. The design is recorded in
  [Power budget](POWER-BUDGET.md); it is not implemented.
* `nvapi64.dll` is the x64 build (BadImageFormat from ARM64); use `nvapia64.dll`.
* Available levers: GPU clock cap (lower clock → lower voltage point → better perf/W, the practical "undervolt"),
  CPU frequency cap and EPP per core class. All only lower power; nothing can raise the firmware package limit.

Measured (Turbo, AC, 25 s sustained, each phase from < 60 °C):

| | CPU Mit/s | GPU TFLOPS FP16 | GPU W | TFLOPS/W | max SoC °C |
|---|---|---|---|---|---|
| uncapped | 629 | 81.1 | 62.8 | 1.29 | 98 (CPU) / 98 (GPU, SwThermal) |
| CPU 2600 MHz, GPU 1500 MHz | 511 (−19 %) | 68.5 (−16 %) | 43.1 (−31 %) | **1.59 (+23 %)** | 70 (CPU) / 87 (GPU, no SwThermal) |

The GPU cap trades 16 % throughput for 31 % less power and removes thermal throttling; the CPU cap trades 19 % for
−28 °C. Sustained uncapped GPU throughput varies run to run (59–81 TFLOPS) with the firmware's thermal state.

### Profile sweep and legacy-mode evaluation (AC, 20 s phases from < 60 °C)

| Config | CPU Mit/s | max SoC °C | GPU TFLOPS | GPU W | TFLOPS/W |
|---|---|---|---|---|---|
| Legacy Balanced (untuned) | 843 | 98 | 68.1 | 52.0 | 1.31 |
| Performance (earlier clean run) | 833–875 | 98 | 81.1 | 62.8 | 1.29 |
| Perf + GPU 2100 / 1800 / 1500 / 1200 / 900 | – | – | 42.5* / 60.3 / 62.3 / 49.3 / 35.8 | 25.9* / 39.8 / 39.3 / 29.6 / 22.4 | 1.64* / 1.52 / 1.58 / 1.67 / 1.60 |
| CPU cap 3000 / 2600 / 2200 | 758 / 687 / 575 | 87 / 73 / 63 | – | – | – |
| **Efficient profile** | 701 | 74 | 46.6 | 27.4 | **1.70** |

\* that phase ran with the firmware holding the GPU at ~1050 MHz (thermal history); sustained GPU throughput varies 27–83 TFLOPS
between runs, so treat single numbers as ±20 %. Patterns that held in every run: any GPU cap ≥ 1200 MHz improves TFLOPS/W by
20–30 % over uncapped; 1500 and 1800 deliver the same throughput (1500 picked: lower voltage); CPU caps cost throughput roughly
linearly but cut SoC temperature fast (3000 MHz: −13 % / −11 °C, 2600: −21 % / −25 °C).

Decision: Silent / Balanced / Turbo replaced by Performance / Efficient / Battery Saver (config v4 migrates Turbo→Performance,
Balanced→Efficient, Silent→Battery Saver, custom modes kept).

Gotcha: WSL could not see `%LOCALAPPDATA%\shb\…` paths from an elevated run, so the GPU load script is now piped to
`python -` over stdin instead of passed as a `/mnt/c/...` path.

### Profiles on battery (2026-12-13)

BIOS F.06, on battery (88 to 80 %), fan mode as each profile sets it, 120 Hz (60 Hz in Battery Saver, where the
optional refresh-rate switch was on). Each phase: `spark mode <profile>`, 25 s to settle, then `spark load idle|cpu|
gpu|both` for 30 to 45 s (the first 4 s are left out of the averages), a single-threaded Python loop (best of 3), and
one run of an LLM probe against a local Basalt server (Qwen3.8-Flash-Next: one 12.4K-token prompt read, then the
median of five greedy 1,024-token generations). System watts are the battery's discharge rate. One run per profile:
treat single numbers as ±10 %.

| | Performance | Efficient | Battery Saver |
|---|---|---|---|
| No load: CPU W / system W / SoC | 13.8 / 30.9 / 69 °C | 3.1 / 16.2 / 58 °C | 0.5 / 10.1 / 53 °C |
| No load, repeated P-E-B-P-E (disturbed, see below): system W | 44.1, 35.4 | 19.9, 14.7 | 11.3 |
| `load cpu`: CPU W / system W / M it/s | 21.9 / 40.4 / 624 | 21.7 / 39.4 / 636 | 7.3 / 16.7 / 352 |
| `load gpu`: GPU W at MHz / system W / G it/s | 19.2 at 1441 / 36.0 / 66.2 | 20.0 at 1488 / 35.8 / 69.1 | 11.4 at 890 / 22.8 / 41.5 |
| `load both`: CPU + GPU W / system W / M it/s, G it/s | 12.8 + 20.2 / 47.9 / 481, 67.3 | 12.6 + 20.3 / 48.5 / 477, 69.2 | 7.5 + 11.7 / 31.4 / 348, 41.5 |
| Single thread (5M `sqrt` loop) | 0.637 s | 0.668 s | 1.620 s |
| LLM prompt read / generation, tokens/s | 1,812 / 111.8 | 1,921 / 113.5 | 1,359 / 76.1 |
| GPU right after the LLM run | 1449 MHz, 21.0 W | 1449 MHz, 20.5 W | 884 MHz, 13.1 W |
| LLM generation: system W / tokens per Wh | 64.3 / 6,260 | 64.2 / 6,360 | 45.7 / 6,000 |

- "No load" was not an idle machine: a file-sync service kept one core busy the whole time (1.5 cores in total over
  all processes). That is why Performance draws so much there: with energy preference 10 and aggressive boost it runs
  that one busy core at top clock (CPU 14 W, SoC 69 °C). Efficient does the same work for 3 W.
- The repeated no-load row is not clean: another project's build ran on up to four cores for 12 s inside the first
  Performance phase (the 44.1 W, SoC 88 °C), and a lighter configure step ran during the three phases after it. It
  confirms the order of the profiles, not the sizes. Two small test programs of that project (0.2 cores together)
  also ran from the end of the first Performance no-load reading onwards, so through every other reading.
- On battery the firmware limits the CPU to about 22 W and the GPU to about 1445 MHz / 20 W whatever the profile.
  Efficient's caps (2600 MHz, 1500 MHz) sit just above those limits, so full-load speed equals Performance.
- Battery Saver does 36 % more CPU work per watt-hour than Performance (21.1 against 15.4 M it/s per system watt).
  For GPU work it lowers the rate, not the energy per unit of work (1.82 against 1.84 G it/s per system watt).
- System draw during LLM generation comes from the sustained telemetry log (a row every 2 s), averaged over the
  generation phase without its first 14 s, because the battery's rate reading follows a change about 12 s late.
- For LLM generation Battery Saver is not the efficient choice: the draw that does not scale down with the clock is
  spread over fewer tokens.
- Not measured here: the same comparison on AC. The laptop went on battery during the first phase, and the run
  was kept as a battery run. On AC the same loads reach CPU 58 W (`load cpu`) and GPU 48 to 52 W at about 2.2 GHz
  (`load gpu`) in Performance, and the LLM probe 125 tokens/s.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/chart-efficiency-dark.svg">
  <img src="images/chart-efficiency-light.svg" width="760" alt="Bar chart of what a charge buys relative to Performance. Estimated runtime in light use: 2.6, 4.9 and 7.9 hours for Performance, Efficient and Battery Saver. CPU work per watt-hour: 1.00, 1.05 and 1.36 times. GPU work per watt-hour: 1.00, 1.05 and 0.99 times. LLM tokens per watt-hour: 1.00, 1.02 and 0.96 times.">
</picture>

### Where the unmetered watts go (2026-12-13)

System draw (battery discharge) minus the CPU-core, GPU and NPU rails is the "unmetered" part. Same day, on battery:

| Load | System W | CPU rail | GPU rail | Unmetered |
|---|---|---|---|---|
| At rest, Battery Saver | 10.5 | 0.4 | 0.6 | 8.7 |
| At rest, Efficient | 16.4 | 6.8 | 0.7 | 8.1 |
| `load cpu`, Performance (busy loops) | 38.1 | 21.5 | 0.9 | 14.9 |
| `load gpu`, Performance (compute shader, 16 MB) | 37.2 | 3.6 | 19.2 | 13.6 |
| `load both`, Performance | 47.4 | 12.3 | 20.3 | 14.0 |
| LLM generation, Performance | 64.3 | 3.6 | 20.3 | 39.5 |
| LLM generation, Efficient | 64.2 | 3.0 | 20.0 | 40.3 |
| LLM generation, Battery Saver | 45.7 | 1.1 | 12.7 | 31.1 |

- The same GPU-rail watts cost 27 W more at the battery when the work is LLM generation than when it is a shader
  that only computes. The CPU rail does not explain it (3 to 4 W in both).
- The extra follows throughput: about 26 W over the compute-only level at 112 tokens/s and about 19 W at 76 tokens/s.
  Over two weeks of battery telemetry with the GPU busy, the median unmetered part was 32 W at 700 to 1000 MHz,
  43 W at 1300 to 1550 MHz and about 51 W above 1550 MHz.
- A CPU load reproduces it without the GPU. Eight processes copying 256 MB buffers (33.5 GB/s copied, so about 67 GB/s
  of memory traffic) drew 76 W with the CPU rail at 29.5 W. Eight processes copying 64 KB buffers, which stay in the
  cores' caches, drew 79 W with the CPU rail at 40 W. With the rail-proportional part taken out, the memory traffic
  accounts for about 10 W, roughly 0.15 W per GB/s. One run at 11 to 17 % battery with an unsteady CPU-rail reading:
  treat the figure as an order of magnitude.
- The Basalt project's own profile (on AC, 2026-11-26, ±20 %) puts generation at about 1.7 GB of memory read per
  token: 190 to 200 GB/s at 112 tokens/s, close to the limit of the memory bus. At 0.10 to 0.15 W per GB/s that is
  19 to 30 W. The measured extra is 26 W.
- The second contributor is proportional to the rails themselves: the cache-bound load drew 22 W beyond its 40 W on
  the CPU rail (conversion losses, the rest of the SoC, fans at full speed), against 6 W beyond 21.5 W in `load cpu`.
- Conclusion: the unmetered watts in LLM work are the memory system (the memory itself, its interface and the SoC's
  path to it), which has no sensor. What is not separated: how much of it is the memory chips and how much the SoC.

The same from the GPU side, with `spark load gpumem` (the GPU copies one 1 GB buffer into another and computes
nothing) against `spark load gpu`, 72 s each, on battery at 53 to 60 %:

| Load | System W | GPU rail | CPU rail | Unmetered | Throughput |
|---|---|---|---|---|---|
| `load gpumem` | 74.0 | 17.3 (1778 MHz) | 4.7 | 51.2 | 228 GB/s of memory traffic |
| `load gpu` | 67.7 | 34.3 (1994 MHz) | 4.6 | 28.0 | 84.8 G it/s |

- With half the watts on the GPU rail, the memory load drew 6 W more at the battery. Its unmetered part is 23 W
  higher: about 0.10 W per GB/s. By the fuel gauge's capacity count the two runs were 83 W and 72 W, so the
  difference may be nearer 28 W.
- The traffic stayed at 223 to 238 GB/s while the GPU clock fell from 1960 to 1450 MHz during the run: the load is
  limited by the memory bus, not by the GPU clock. The GPU rail fell by 5 W and the system draw by about 6 W.
- The SoC sensor read 71 °C during the memory load and 76 °C during the compute load, although the memory load drew
  more in total. That points to heat away from the SoC sensor, such as the memory chips. It is a hint, not a proof.
- Limits of this run: one run each. About three CPU cores were busy with other programs. With the GPU busy the
  firmware held them to 4 W on the CPU rail, but the unmetered level is higher than in the table above (28 W against
  14 W for the compute load), so only the difference within this run is used.
- Not explained: the GPU ran at about 2.0 GHz and 34 W on battery here, against 1.44 GHz and 19 W in the morning
  runs. The laptop had lost AC 70 s before this run started.
- On AC the same quantity can be seen while the battery is low and the adapter is at its limit: the charge rate falls
  by what the system takes. That reading was too noisy for more than a rough check (LLM traffic on AC squeezed the
  charge rate from about 40 W to 8 W).

### Display stalls ("halts") — 2026-11-21

Application log, WER `LiveKernelEvent`: 507 live dumps in 19 bursts over 12 h, always the triplet **0x1A8**
(VIDEO_DXGKRNL_BLACK_SCREEN_LIVEDUMP), **0x1B8** (VIDEO_MINIPORT_BLACK_SCREEN_LIVEDUMP) and **0x31C8** (likely the
power-button-hold live dump variant of 0x1C8), filed under `LiveKernelReports\WATCHDOG`.

| Preceded by | Bursts |
|---|---|
| Modern Standby exit (Kernel-Power 507) | 13:11, 17:42, 17:47 |
| AC/battery change, incl. flapping (105 ×3–6 within seconds) | 16:06, 16:25, 21:03, 21:16, 21:19 |
| nothing (heavy GPU / WSL CUDA work) | 13:26, 16:09–16:37, 17:50, 19:00–20:20 |

The first bursts predate SparkHelper (first run ~18:30). Conclusion: NVIDIA display-driver behaviour on display
transitions; SparkHelper mitigations: power-source debounce (8 s stable), skip redundant locked-clock calls (state per
boot + standby exit), time-boxed NVML calls, slower polling on battery, `spark events` + stall alerts for reporting.

A separate finding: on battery the first `SetGpuLockedClocks` after the GPU power-gates can block ~40 s
(nvidia-smi -lgc also > 25 s) — hence the time-box and the 3-minute task limit.

### G-Helper feature comparison

| G-Helper | SparkHelper |
|---|---|
| Silent/Balanced/Turbo with power limits + fan curves | Performance / Efficient / Battery Saver (EPP, CPU+GPU clock caps, firmware thermal presets on HP; no power limit/fan curve on N1X) |
| Auto-switch on AC/battery | ✅ (per-source memory) |
| Auto screen refresh (60 Hz on battery) | ✅ opt-in (display transitions trigger driver stalls) |
| Temperatures, battery status | ✅ + battery health, drain test, runtime estimate |
| NVIDIA OC / undervolt | GPU clock cap (offsets locked 0..0 by driver) |
| Metrics overlay | Hover ball (live bubble) |
| Hotkeys | ✅ Ctrl+Alt+Shift+P cycles profiles |
| Driver/BIOS updates | SparkHelper updates itself from GitHub releases (in-app updater). Driver and BIOS updates are not handled. |
| Charge limit, RGB, Anime Matrix, peripherals, GPU modes | ✗ OEM/dGPU-specific |

### Fan levers

* ACPI **system cooling policy** (`SYSCOOLPOL`, per power scheme, no admin): Windows default Active on AC, Passive on battery.
  Turbo now sets Active on both (fan ramps before CPU throttling on battery too); Silent sets Passive. (Profile names
  of that time; they became Performance, Efficient and Battery Saver.)
* (OEM-specific, not shipped) HP BIOS **Fan Always On** via `SetBIOSSetting`. Removed to keep SparkHelper vendor-neutral.
* Later: firmware **thermal presets** through a provider, which on the HP OmniBook is the HP BIOS WMI thermal-profile
  command. They select one of the firmware's own fan and power tables. [Fan control](FAN.md)
* No fan curve / RPM interface exists on this model.

## 4. Case studies

| Project | License | What we took (ideas, not code) |
|---|---|---|
| [G-Helper](https://github.com/seerge/g-helper) | GPL-3.0 | Single-window + tray UX, mode presets with per-mode settings, power overlay / boost / lid via `powrprof`, NVML via P/Invoke, battery-saver awareness. Its fan/TDP path is ASUS ACPI (`\\.\ATKACPI`) — no equivalent here. |
| [all-smi](https://github.com/lablup/all-smi) | Apache-2.0 | N1X specifics: NPU is a second NVML handle (`DLA-` UUID, brand 19), NPU power needs field 186, `0 C` threshold sentinel, framebuffer carve-out classification. |
| [wattop](https://github.com/sravanpannala/wattop) | Apache-2.0 | EMI rails via `\Energy Meter(*)\Power` (absent on N1X), stale-tick handling, battery IOCTL. |
| [gputaskman](https://github.com/shanselman/gputaskman) | — | Per-process GPU memory via Windows counters (future). |
| [rtx-spark-ai-control](https://github.com/cohenskocny/rtx-spark-ai-control) | — | Telemetry via `nvidia-smi` CSV; confirms no fan/TDP control available. |

SparkHelper is an independent implementation; no source was copied from the GPL project.

## 5. Roadmap

The goal: a G-Helper for RTX Spark laptops, one native Windows on Arm tray app that manages the laptop without the maker's software stack.

- [ ] GPU power (TDP) limit and undervolt, once NVIDIA's driver supports them on the N1X. Both are probed on every run (`spark tune`, `spark undervolt probe`); on driver 621.24 neither is offered.
- [ ] Power budget: hold total draw under a target with the GPU clock cap. [Design](POWER-BUDGET.md)
- [ ] Providers for other makers' laptops. [Guide](THERMAL-PROVIDERS.md)
- [x] Firmware allocation info (read-only, via NVIDIA app console.log).
- [x] Verified the console.log format against a real entry (NVIDIA app 11.0.9.588, 2026-11-21); a unit test uses it.
- [ ] Ask NVIDIA (feedback / forum) for MCP tools: GPU memory allocation get/set, perf stats incl. CPU power, fan settings.
- [x] Elevated one-shot HP BIOS WMI inventory (read-only) to look for thermal-profile settings.
- [x] Elevated tuning helper via Task Scheduler (logon + resume + on-demand), like G-Helper.
- [x] Start the tray app with Windows (user-level Run key or task).
- [x] Auto-switch profile on AC/battery change (task trigger: System log, Microsoft-Windows-Kernel-Power, event 105).
- [x] Verified the event trigger with real unplug / replug (6–12 s to switch).
- [ ] Per-app profiles (e.g. Performance while `ollama` / a game runs).
- [ ] Show running LLM servers' GPU memory next to the memory planner.
- [x] Self-update check against GitHub releases.
- [ ] Localization.
- [x] Battery-drain comparison of the profiles (needs an unplugged run: `spark powertest`).
- [ ] Per-process GPU memory (gputaskman approach).
