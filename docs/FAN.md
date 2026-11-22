# Fan control on Windows on Arm — findings (2026-11-21, HP OmniBook X 14, RTX Spark N1X)

## What the firmware exposes (ACPI tables, readable without admin from `HKLM\HARDWARE\ACPI\DSDT`)

- `\_SB.FAN0`, `_HID PNP0C0B` (ACPI fan) with **`_FSL`** (set level), **`_FST`** (status: level + RPM), `LRPM`/`URPM`/`GRAN`
  and a `_DSM` (matches Microsoft's fan `_DSM` for speed range / granularity). **No `_FIF` / `_FPS`**, so Windows does not
  treat it as an ACPI 4.0 fine-grained fan.
- Thermal zones `TSOC`, `TZ01`: `_TMP`, `_CRT`, `_HOT` only — **no `_ACx` / `_ALx` active-cooling trip points**, so
  Windows' thermal manager never drives the fan; the EC/firmware runs its own curve.
- `FAN0` depends on `\_SB.FFA0` = `ACPI\ARML0002` "Microsoft FF-A Compliant System" (`ffadrv`), and the DSDT has an
  `AFFH` OperationRegion in space `0x7F` (**FFixedHW**). The fan methods reach the embedded controller through
  **Arm FF-A secure-firmware calls**, the standard Windows-on-Arm EC design (cf. Microsoft Open Device Partnership
  "EC services": battery / thermal / fan over FF-A).

## What Windows lets user mode do

- Fan device interfaces exist: `GUID_DEVICE_FAN` and `GUID_DEVINTERFACE_THERMAL_COOLING` on `ACPI\PNP0C0B\0`, plus
  `GUID_DEVICE_THERMAL_ZONE` on both zones. A normal user can open them (read/write), but the documented thermal IOCTLs
  (`QUERY_INFORMATION`, `READ_TEMPERATURE`, `READ_POLICY`) complete with **0 bytes** — acpi.sys serves them only to the
  in-kernel thermal manager. No user-mode read or write of fan level/RPM.
- The ACPI device has no function driver (`machine.inf, NO_DRV`).
- What does work from user mode: the ACPI cooling policy (`SYSCOOLPOL`, Active/Passive) — already in SparkHelper profiles.

## The universal path (not implemented — needs a kernel driver)

A small KMDF function/filter driver for `ACPI\PNP0C0B` that sends `IOCTL_ACPI_EVAL_METHOD` to the PDO for `_FST`
(read RPM/level) and `_FSL` (set level 0–100 %), and exposes a user-mode IOCTL — the same thing Linux's `acpi_fan` does.
It would work on any Windows-on-Arm laptop whose firmware implements `_FSL/_FST` (this one does), independent of OEM.

Blockers / risks before building it:
1. Needs the WDK (ARM64) and **driver signing**: test-signing requires disabling Secure Boot; public release needs
   attestation signing (EV certificate + Microsoft Partner Center).
2. The EC runs its own fan loop and may override `_FSL`; behaviour must be verified (read back `_FST`).
3. `_FST` RPM reading would be the safe first step (read-only), then `_FSL` with an automatic revert.

## Next steps
- [ ] Decode `_FSL`/`_FST` AML fully (iasl disassembly) to confirm they forward to the FF-A EC service.
- [ ] Check Microsoft ODP EC fan/thermal service message format.
- [ ] Prototype read-only `_FST` driver under test-signing (user decision: Secure Boot off on the test machine).
