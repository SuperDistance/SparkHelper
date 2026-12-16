# Fan control on Windows on Arm

## Firmware fan mode (HP)

Run `spark fan preset` to see which built-in provider matches your laptop, its available presets, and their IDs. This section documents the HP provider. [Contribute support for another laptop](THERMAL-PROVIDERS.md)

Windows on Arm has no generic way to set a fan curve. Laptops run their own fan tables in the embedded controller (EC). On HP laptops, the OEM's software chooses one of those tables through the HP BIOS WMI **thermal profile** (command `0x4C`). SparkHelper uses the same call. It is an optional platform extension:

- On the **HP OmniBook X 14-ks (board 8F22)**, where the values below were measured, it works as described here.
- On **another HP laptop** that has the interface, the presets are **experimental**. The same value may select a different fan or power table there, so SparkHelper shows **Enable (experimental)…** instead of the list and makes no firmware call until you confirm (or run `spark fan experimental on`).
- On a laptop **without the interface**, the control is disabled and nothing is called.

| Fan mode | HP code | EC register 0x95 | Used by |
|---|---|---|---|
| Adaptive (firmware default) | 5 | 8 | Efficient, Battery Saver, and custom profiles copied from them |
| Performance | 1 | 0 | Performance, and custom profiles copied from it |
| Balanced | 0 | 1 | — |
| Cool | 2 | 2 | — (**limits power**, see below) |
| Quiet | 3 | 3 | — (**limits power**, see below) |

**Cool and Quiet are not "more cooling".** They are HP's power-limited tables. On 2026-11-22, a steady CUDA matmul load ran at 95–96 % utilization while only the fan mode changed (no GPU clock calls, no power-scheme writes). Each change took effect within 2 s:

| Fan mode | GPU under load | Throughput |
|---|---|---|
| Adaptive / Performance / Balanced | P0–P4, 1.6–2.3 GHz, 45–71 W | 60–92 TFLOPS |
| Cool / Quiet | **P8, 730–890 MHz, 6–11 W**, clock reason 0x400 | 2.5–17 TFLOPS |

The EC keeps the mode across a warm reboot.

**All six codes the firmware accepts** (anything else maps to EC value 8, the same as Adaptive). The GPU-only rows come from
the clean run above. The CPU+GPU rows come from a 20-thread CPU burn plus the CUDA matmul. In that run the GPU load started
late, so treat differences under about 10 % as noise. Fan RPM is not readable on this firmware, so fan speed itself was not
measured.

| Code | EC 0x95 | Name | GPU alone | CPU+GPU: CPU work | CPU+GPU: GPU TFLOPS | Verdict |
|---|---|---|---|---|---|---|
| 5 | 8 | Adaptive (default) | 1.6–2.3 GHz, 48–71 W | 42.6 k ops/s | 65 | good default |
| 0 | 1 | Balanced | ~1.7 GHz, ~54 W | 46.0 k | 70 | same class as Adaptive |
| 1 | 0 | Performance | 1.6–2.3 GHz, 47–68 W | 47.5 k (highest) | 59 | strongest fan: ~13 % more heat removed in the CPU A/B test |
| 2 | 2 | Cool | P8, ~800 MHz, 6–11 W | 36.7 k (−14 %) | 14 | power-limited |
| 3 | 3 | Quiet | P8, ~800 MHz, ~7 W | 34.4 k (−19 %) | 15 | power-limited |
| 4 | 5 | (unlabeled) | not measured alone | 42.2 k | 46 (−30 %) | moderate GPU limit, probably a power-saver table; not offered in the app |

Codes 0, 1 and 5 are within noise of each other for throughput. The real choices are: Performance for long, hot work;
Adaptive or Balanced for everything else; Cool or Quiet only when silence matters more than speed. If a profile uses Cool or Quiet, the app warns when you pick it. The app also shows a tray warning, and `spark status` prints a hint, when the GPU stays in P8 below 1 GHz while busy without a configured cap.

```powershell
spark fan status
spark fan mode performance
spark fan mode adaptive
```

Writing the mode needs administrator rights, so the tuning helper applies it on every profile switch and again at logon and after resume. The firmware resets the mode to Adaptive after hibernate. **Restore Windows defaults** and **Remove helper** set Adaptive again. In the app, choose a mode per profile in **Tuning & settings → Display & fan → Saved thermal preset**.

**Measured on the HP OmniBook X N1X** (BIOS F.05, on AC, 20-thread CPU load for 120 s per run, about 1 minute cool-down between runs). The SoC reached about 98 °C in every run, so this load is thermally limited:

| Run | Mode | First 30 s, ops/s | Last 60 s, ops/s | Last 60 s, CPU W |
|---|---|---|---|---|
| 1 | Adaptive | 53,420 | 55,102 | 38.5 |
| 2 | Performance | 63,861 | 58,458 | 43.6 |
| 3 | Adaptive | 56,190 | — (GPU workload started) | — |

At the same temperature limit, Performance removed about 13 % more heat than Adaptive (43.6 W vs 38.5 W of CPU power), which can only come from more airflow. Throughput was about 20 % higher in the first 30 s and about 6 % higher sustained. Background activity on the machine adds noise, so repeat `spark perftest` on your own laptop.

The firmware also lists HP "gaming" commands (`0x20008`: max fan, fan speed, power limits). On this ARM BIOS they are stubs that store a value nobody reads, so SparkHelper does not use them.

## Windows cooling policy

Set the current profile's plugged-in and battery cooling preferences in **Tuning & settings → Display & fan** or from the CLI.

```powershell
spark fan status
spark fan policy ac active
spark fan policy battery passive
spark fan policy battery default
```

Where the platform supports it, Active asks Windows to prefer active cooling before processor throttling. Passive asks it to throttle first. **Windows default** uses the value SparkHelper saved when it first read Windows settings for that power source. SparkHelper saves the setting with the profile and applies it again when it selects that profile. On the HP OmniBook X F.05, the embedded controller independently manages fan RPM. [Windows thermal management](https://learn.microsoft.com/en-us/windows-hardware/drivers/kernel/global-thermal-mgmt)

## HP OmniBook X 14-ks000, RTX Spark N1X, BIOS F.05

This machine enumerates `ACPI\PNP0C0B\0` (`\_SB.FAN0`), thermal zones `TSOC` and `TZ01`, and the Microsoft FF-A device `ACPI\ARML0002`. The DSDT disassembly shows how those pieces are wired.

| Interface | Firmware behavior |
|---|---|
| `FAN0._FSL` | Its entire body assigns `Arg0` to the AML variable `FSLV`. `_FST` can echo the changed control field while the physical fan speed stays the same. |
| `FAN0._FST` | Returns cached `FSLV` and `F1CS` as the control and RPM fields. On an EC notification, `SFNN` calls `F1LS`, which reads RPM over FF-A, updates the cache and control band, then notifies Windows. |
| `FAN0._DSM` | Implements the Microsoft fan-noise signal. Function 2 stores notification bounds in AML variables. The DSDT has no other consumer of those bounds. |
| ACPI fan and thermal-zone objects | The DSDT has no fan `_FIF` or `_FPS` and no thermal-zone `_ACx` or `_ALx` associations. Windows can observe firmware-managed fans via `_FST` and notifications. Windows thermal-zone fan control uses active trip points and D-states. |

The DSDT was read from `HKLM\HARDWARE\ACPI\DSDT` (SHA-256 `66e0fc9c32649797f117e7f13cff321808075f0704223ca29b8e2f717654eec0`) and disassembled with ACPICA `iasl` 20260408. The Windows design guide documents notification-based fan telemetry and lists `_FSL` outside its supported fan extensions. The firmware reads RPM using a service UUID different from the Open Device Partnership's published thermal service. The public FF-A EC specification lists no matching fan-curve command. [Windows thermal design guide](https://learn.microsoft.com/windows-hardware/design/device-experiences/design-guide) · [ODP FF-A EC specification](https://github.com/OpenDevicePartnership/odp-embedded-controller/blob/main/docs/src/specs/ec_interface/ffa/README.md) · [ACPICA releases](https://github.com/open-acpica/acpica/releases)

## Other paths checked

- **Windows ACPI device stack.** Earlier user-mode thermal IOCTL probes returned no payload. Microsoft documents ACPI method evaluation for kernel drivers and UMDF drivers in the relevant device stack. Both would see the same cached status and non-actuating `_FSL` on F.05. [Evaluating ACPI control methods](https://learn.microsoft.com/en-us/windows-hardware/drivers/acpi/evaluating-acpi-control-methods)
- **WMI and NVML.** `Win32_Fan` reports a generic Cooling Device without `VariableSpeed` or `DesiredSpeed` here. Windows leaves WMI `SetSpeed` unimplemented. `nvidia-smi` reports `N/A` for the N1X GPU fan. NVIDIA documents fan APIs for discrete devices with dedicated fans. [Win32_Fan](https://learn.microsoft.com/en-us/windows/win32/cimwin32prov/win32-fan) · [NVML device queries](https://docs.nvidia.com/deploy/nvml-api/latest/api/group__nvmlDeviceQueries.html)
- **HP BIOS.** An elevated HP BIOS WMI query confirmed the `Fan Always On` toggle is present and was Disabled on the test laptop. HP documents it as a model-specific setup option. [HP BIOS setup guide](https://support.hp.com/us-en/document/ish_3900499-3190557-16)

A free-form fan curve (RPM per temperature) would need an EC interface that HP does not expose on this model. The firmware fan mode above selects among HP's own EC fan tables, and that path does change the fan.

## Capture RPM events

Run the first command in an elevated terminal or as a member of Performance Log Users. The second reads an existing ETL file and needs only file access.

```powershell
spark fan trace --seconds 30 --csv fan-rpm.csv
spark fan trace --etl capture.etl --csv fan-rpm.csv
```

SparkHelper enables `Microsoft-Windows-Kernel-Acpi` thermal events in a temporary Windows trace session and reads RPM from fan rundown and status events (IDs 13 and 15). Firmware may report samples only on a status change or provide no samples. The capture starts no workload. CSV contains event time, ACPI fan name and RPM. Use a new CSV filename for each run. [Windows ETW permissions](https://learn.microsoft.com/en-us/windows/win32/etw/controlling-event-tracing-sessions) · [Microsoft thermal diagnostics](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/examples--requirements-and-diagnostics)

On the HP F.05 test laptop, a 15-second idle capture and a trace spanning a 20-second E-core load both exported zero RPM samples. The load trace contained genuine ACPI thermal events. Live fan RPM availability remains unverified for this firmware.
