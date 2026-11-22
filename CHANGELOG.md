# Changelog

All notable changes. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions: [SemVer](https://semver.org/).

## [Unreleased]

## [0.2.0]

### Added
- Tuned profiles **Performance**, **Efficient** (default) and **Battery Saver** with EPP, CPU frequency cap and GPU clock cap; they replace Silent / Balanced / Turbo (config migrates automatically).
- **Auto-switch** profiles on AC/battery change, remembering the last profile per power source.
- **Tuning helper**: one-time elevated install (Program Files + scheduled task) that applies the GPU cap at logon, on resume, on AC/battery change and on every profile switch without UAC prompts.
- **Memory planner** (`spark memory plan`, tray › Plan split…): recommends a RAM/VRAM split for a workload within the firmware's limits.
- Self-contained firmware allocation info: cached across NVIDIA app restarts, estimated when never seen, reconciled with DXGI (detects applied/pending restarts).
- `spark tune` capability report (NVML + NVAPI + CPPC), `spark gpu-clock`, `spark perftest`, CPU `--freq-max` / `--epp`.
- Tray app: live sparklines, on-screen notice on profile change, global hotkey (Ctrl+Alt+Shift+P) to cycle profiles, start with Windows.

### Changed
- Tray app polls every 3 s while hidden (1 s when open) and skips UI work in the tray.
- Release builds no longer compress inside the exe (≈90 MB less RAM); the zip is compressed instead.
- GPU benchmark script is piped to WSL over stdin (works from any install folder).

### Removed
- OEM-specific (HP BIOS) code — SparkHelper only uses NVIDIA and Windows interfaces.

## [0.1.0]
- First version: sensors (NVML, PDH, battery, DXGI), Windows power controls, NVIDIA Battery Boost via the NVIDIA app MCP server, unified-memory view, capability probe, CLI and tray app.
