# Compatibility

SparkHelper targets **Windows 11 on Arm64 with an NVIDIA RTX Spark (N1X) SoC**. It only uses NVIDIA driver and Windows
interfaces, so any N1X laptop should work; what each machine exposes is reported by `spark probe` and `spark tune`.

| Device | SoC / memory | Driver | Status | Notes |
|---|---|---|---|---|
| HP OmniBook X Laptop 14-ks000 | N1X 6144-core GPU, 20-core CPU, 128 GB | 617.21 – 621.24 | ✅ tested | Development machine. No TDP / VF offset / fan control exposed; GPU clock cap works. |

**Help fill this table:** open a [device report](../../issues/new?template=device_report.yml) with the output of
`spark probe` and `spark tune` (they contain no personal data; remove anything you prefer not to share).

## Requirements

- Windows 11 24H2 or later on Arm64.
- NVIDIA RTX Spark driver (provides `nvml.dll` and `nvapia64.dll`).
- Optional: NVIDIA app (Battery Boost toggle, exact firmware allocation limits).
- Optional: WSL2 + CUDA PyTorch at `/opt/bench` for `spark perftest` GPU phases.
