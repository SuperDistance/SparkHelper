# Compatibility

SparkHelper targets Windows 11 24H2 or later on Arm64 with an NVIDIA RTX Spark (N1X) SoC and its NVIDIA driver. The driver supplies `nvml.dll` and `nvapia64.dll`. GPU and laptop features depend on the interfaces exposed by the driver, firmware and Windows. Development builds and unit tests can also run on Windows x64. [Development setup](../CONTRIBUTING.md#development)

## Verified hardware

| Device | Test environment | Coverage |
|---|---|---|
| HP OmniBook X 14-ks000, 128 GB | N1X, board 8F22, Windows 11 build 28000, BIOS F.05/F.06, NVIDIA drivers 617.21 and 621.24 across different tests | Development machine. See the feature-specific results below. |
| Other RTX Spark laptops or firmware revisions | Device reports welcome | Core features are probed at runtime. Verify which readings and controls are available on your device. |

| Feature | What to expect |
|---|---|
| Power profiles and telemetry | Windows power settings and NVIDIA sensors are queried at runtime. Availability of CPU watts, GPU/NPU watts, temperatures and battery readings can vary. CPU watts can come from Windows energy meters, NVIDIA FrameView or the NVIDIA app, depending on what is available. |
| GPU clock cap | Verified on the development laptop. Profile caps need the tuning helper or elevation. The tested N1X driver leaves power-limit and voltage-offset control locked. [GPU capability findings](UNDERVOLT.md) |
| Cooling and fan mode | Windows cooling policy and HP firmware fan mode are separate settings. On the tested OmniBook X, the HP thermal profile selects a firmware fan table. Raw fan RPM and custom fan curves are unavailable on this machine. [Fan investigation](FAN.md) |
| Sustained performance | Monitoring is the default. Experimental re-sends require the validated HP OmniBook X 14-ks configuration (board 8F22, BIOS F.06, matching ACPI table), power and thermal guards, and explicit approval. [Validated firmware and controller behavior](SUSTAINED.md) |
| Unified memory and Battery Boost | The app can show the current RAM/VRAM split and plan an allocation. NVIDIA app data can provide exact firmware bounds, pending restart state, and the optional Battery Boost control. Use the NVIDIA app to change the allocation. |

## Check your machine

From the extracted ZIP folder, run these in PowerShell. Missing or limited entries indicate features that the current software or hardware does not expose to SparkHelper. An `ADM` entry means that particular probe needs administrator access.

```powershell
.\spark.exe probe
.\spark.exe tune
```

To share your results, follow the [device report instructions](../CONTRIBUTING.md#device-reports).
