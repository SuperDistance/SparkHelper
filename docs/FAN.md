# Fan control on Windows on Arm

Set the current profile's plugged-in and battery cooling preferences in **Tuning & settings → Display & fan** or from the CLI.

```powershell
spark fan status
spark fan policy ac active
spark fan policy battery passive
spark fan policy battery default
```

Where the platform supports it, Active asks Windows to prefer active cooling before processor throttling. Passive asks it to throttle first. **Captured default** uses the value SparkHelper saved when it first read Windows settings for that power source. SparkHelper saves the setting with the profile and applies it again when it selects that profile. On the HP OmniBook X F.05, the embedded controller independently manages fan RPM. [Windows thermal management](https://learn.microsoft.com/en-us/windows-hardware/drivers/kernel/global-thermal-mgmt)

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

A writable curve on this model would require an HP-supported interface or firmware change that can actuate the fan and return control to firmware.

## Capture RPM events

Run the first command in an elevated terminal or as a member of Performance Log Users. The second reads an existing ETL file and needs only file access.

```powershell
spark fan trace --seconds 30 --csv fan-rpm.csv
spark fan trace --etl capture.etl --csv fan-rpm.csv
```

SparkHelper enables `Microsoft-Windows-Kernel-Acpi` thermal events in a temporary Windows trace session and reads RPM from fan rundown and status events (IDs 13 and 15). Firmware may report samples only on a status change or provide no samples. The capture starts no workload. CSV contains event time, ACPI fan name and RPM. Use a new CSV filename for each run. [Windows ETW permissions](https://learn.microsoft.com/en-us/windows/win32/etw/controlling-event-tracing-sessions) · [Microsoft thermal diagnostics](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/examples--requirements-and-diagnostics)

On the HP F.05 test laptop, a 15-second idle capture and a trace spanning a 20-second E-core load both exported zero RPM samples. The load trace contained genuine ACPI thermal events. Live fan RPM availability remains unverified for this firmware.
