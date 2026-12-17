# Compatibility

SparkHelper targets Windows 11 24H2 or later on Arm64 with an NVIDIA RTX Spark (N1X) SoC and its NVIDIA driver. The driver supplies `nvml.dll` and `nvapia64.dll`. Development builds and unit tests also run on Windows x64. [Development setup](../CONTRIBUTING.md#development)

It has been developed and measured on **one laptop**. Everything below follows from that: what is universal runs everywhere, and anything tied to one vendor, model or firmware is off, or opt-in and labelled experimental, on every other machine.

## Verified hardware

| Device | Test environment | Coverage |
|---|---|---|
| HP OmniBook X 14-ks000, 128 GB | N1X, board 8F22, Windows 11 build 28000, BIOS F.05/F.06, NVIDIA drivers 617.21 and 621.24 across different tests | Development machine. Every feature was exercised here. |
| Other RTX Spark laptops or firmware revisions | None yet. [Device reports](../CONTRIBUTING.md#device-reports) are welcome | Universal and NVIDIA features are probed at runtime. Model-specific features stay off or experimental. |

## What runs where

| Feature | Depends on | On another laptop |
|---|---|---|
| Power profiles: Windows power mode, CPU energy preference, boost, cooling policy, lid action | Windows | Works. The built-in profiles are the **generic** set: no CPU or GPU clock caps, no firmware preset. **Auto-switch starts off.** |
| Tuned profile caps (CPU 1800–3000 MHz, GPU 900–1500 MHz) | Measured on the OmniBook X 14-ks | Not applied. You can set your own caps in **Tuning & settings**. |
| Sensors: GPU and NPU watts, clocks, temperatures, battery, thermal zones | NVIDIA driver (NVML), Windows | Shown where the driver and Windows report them. CPU watts need a Windows energy meter, NVIDIA FrameView or the NVIDIA app. The temperature tile is labelled **Hottest thermal zone** unless a provider knows which zone is the SoC. |
| GPU clock cap | NVIDIA driver (NVML locked clocks) | Available when an NVIDIA GPU answers through NVML; disabled with a reason otherwise. Needs the tuning helper or elevation. Power-limit and voltage-offset control stay locked on the tested driver. [GPU capability findings](UNDERVOLT.md) |
| Unified memory planner | RTX Spark memory carve-out | Enabled when the GPU's memory is carved out of system RAM. With a discrete GPU the tile shows video memory and the planner is off. |
| Battery Boost | NVIDIA app | The dashboard switch and `spark battery-boost` are enabled when the NVIDIA app reports it as supported. A profile changes it only if you saved a Battery Boost setting in that profile. |
| Firmware thermal presets (fan mode) | A built-in provider for the laptop's firmware | **Validated** on the HP OmniBook X 14-ks (board 8F22). On any other HP laptop with HP's BIOS WMI interface they are **experimental**: nothing is read or written until you enable them. Without a provider the control is disabled. [Fan investigation](FAN.md) |
| Sustained performance controller | A built-in provider that validated this model and firmware | **Experimental everywhere**, and available only on the OmniBook X 14-ks with board 8F22, BIOS F.06 and the matching ACPI table. Monitoring and diagnosis work on any laptop. [Validated firmware and controller behavior](SUSTAINED.md) |
| Battery temperature | The sustained provider's firmware call | Read only on a laptop that provider recognizes. |
| GPU undervolt | — | Report only. SparkHelper has no write path. [Findings](UNDERVOLT.md) |

### Experimental firmware presets on another HP laptop

HP's BIOS WMI class exists on most HP laptops, but which fan and power table each value selects was measured on one model. On another HP model SparkHelper shows **Enable (experimental)…** in **Tuning & settings → Display & fan** instead of the preset list, and makes no firmware call until you confirm. From the CLI:

```powershell
.\spark.exe fan experimental        # shows whether this laptop is experimental, and why
.\spark.exe fan experimental on     # opt in for this laptop model
.\spark.exe fan experimental off
```

The opt-in is stored with the provider, maker, model and board, so a copied `config.json` enables nothing on a different machine. If presets work on your model, please send a [device report](../CONTRIBUTING.md#device-reports) so it can be validated.

## Check your machine

From the extracted ZIP folder, run these in PowerShell. Missing or limited entries indicate features that the current software or hardware does not expose to SparkHelper. An `ADM` entry means that particular probe needs administrator access.

```powershell
.\spark.exe --version
.\spark.exe probe
.\spark.exe tune
.\spark.exe sustained status
```

To share your results, follow the [device report instructions](../CONTRIBUTING.md#device-reports). To add support for your laptop, see the [provider guide](THERMAL-PROVIDERS.md).
