# SparkHelper CLI

Run `spark.exe` in PowerShell from the folder containing the two extracted executables. Use the full path when running it from another folder.

```powershell
.\spark.exe --version
.\spark.exe --help
.\spark.exe status
```

From the repository root, `dotnet run --project src/SparkHelper.Cli -- status` reads live sensors on a supported laptop. Use `dotnet run --project src/SparkHelper.Cli -- selftest` to check parsing and memory planning without an RTX Spark device. [Development setup](../CONTRIBUTING.md#development)

## Sensors and diagnostics

| PowerShell command | Result |
|---|---|
| `.\spark.exe status` | One-shot sensors, Windows power settings and unified memory. |
| `.\spark.exe monitor --csv log.csv` | Live sensor readings at the default 1 Hz and a local CSV. Press Ctrl+C to stop or pass `--duration` in seconds. |
| `.\spark.exe probe` | Interfaces that Windows, the driver and firmware expose. |
| `.\spark.exe tune` | GPU clock, offset, power-limit and voltage capabilities, plus Windows CPU settings. |
| `.\spark.exe fan status` | Windows and profile cooling policy and, on compatible HP firmware, fan mode. Live HP fan-mode readback requires elevation. |
| `.\spark.exe fan trace --seconds 30 --csv fan-rpm.csv` | Trace Windows ACPI fan RPM events, where available. Live capture requires elevation. |
| `.\spark.exe load both --seconds 300` | Full load on every CPU core and the GPU for five minutes, with power, clocks, temperature and throughput every 5 s and averages at the end. `cpu` or `gpu` loads one of them, `gpumem` makes the GPU copy 2 GB of buffers (a load limited by memory traffic, like text generation with a local model), `idle` takes the readings without a load, and `--cool-to 65` waits for the SoC to cool first. |
| `.\spark.exe efficiency suggest` | Keep OneDrive and its sync service in Windows Efficiency mode (efficiency cores, low clocks). `efficiency add NAME` adds another app, `efficiency list` shows the list, `efficiency clear` ends it. |
| `.\spark.exe sustained guard --charger 30` | Turn the charger pause on: automatic re-sends wait while the battery charges at 30 W or more, or loses charge on AC. `--charger 0` turns it off again (the default). |
| `.\spark.exe update` | Compare this build with the latest release on GitHub. It installs nothing; the tray app's update window does that. Add `--json` for JSON output. Exit code 1 when GitHub can't be asked. |
| `.\spark.exe events --hours 24` | Recent display-driver stalls and preceding power or standby events. |
| `.\spark.exe memory` | Current RAM/VRAM split, firmware allocation info and a what-if table. |
| `.\spark.exe memory plan --preset gaming` | Recommend a split for a workload preset, sized for the installed memory. Without arguments it lists the presets. |
| `.\spark.exe memory plan --llm 70 --bits 4 --ctx 32` | Estimate a split for a 70B model at 4 bits with a 32k context. Apply your chosen split in the NVIDIA app. |
| `.\spark.exe sustained status` | Detected sustained provider, firmware compatibility, power telemetry, NVPCF health and controller status. |
| `.\spark.exe undervolt probe` | Read-only GPU voltage, voltage-frequency curve and offset capability report. Add `--json` for JSON output. |

[Device report instructions](../CONTRIBUTING.md#device-reports) · [Fan control](FAN.md) · [Sustained performance](SUSTAINED.md) · [GPU voltage capabilities](UNDERVOLT.md)

## Profiles and tuning

Run `.\spark.exe help` for every command, or `.\spark.exe help fan` (or `fan --help`) for one command's lines. A mistyped command or wrong arguments print one line to stderr and exit with 2; an error while running exits with 1.

Run `.\spark.exe mode` (or `profile`) to list saved profiles and `.\spark.exe service status` to check for the tuning helper, whether it is the same build as this `spark.exe`, and its recent task results. The commands below change settings.

```powershell
.\spark.exe mode efficient
.\spark.exe auto on --ac efficient --battery "battery saver"
.\spark.exe cpu --freq-max 2600 --epp 20
.\spark.exe gpu-clock --max 1500
.\spark.exe gpu-clock --reset
.\spark.exe fan mode performance
.\spark.exe fan policy battery passive
.\spark.exe lid sleep --ac-only
.\spark.exe battery-boost on
.\spark.exe restore
```

- `mode NAME` applies a saved profile and remembers it for the current power source. Quote names with spaces. `auto` changes which profiles are selected when the power source changes.
- `cpu` changes the selected Windows CPU settings directly. `gpu-clock` sets a temporary GPU clock range directly and requests UAC approval if needed. Use `settings set --profile NAME` to save a cap as part of a profile.
- `fan mode` sets the current profile's compatible HP firmware fan table (`performance`, `balanced`, `cool`, `quiet` or `adaptive`). `fan policy` changes the current profile's Windows cooling policy for `ac` or `battery`.
- `lid` shows the Windows lid-close action for AC and battery. `lid nothing|sleep|hibernate|shutdown` sets it for both, or only for AC with `--ac-only`.
- `battery-boost` shows NVIDIA Battery Boost, and `battery-boost on` or `off` changes it. It talks to the NVIDIA app's MCP server, so the NVIDIA app must be running, and it refuses the change when the app reports that the laptop does not support Battery Boost.
- `service install` and `service uninstall` install and remove the optional privileged scheduled task. `restore` attempts to restore the captured Windows power settings and, via the helper or elevation, the GPU cap and HP fan mode. Check the printed results and any queued helper work. [Restore and removal steps](../README.md#restore-update-remove)

## Benchmarks

```powershell
.\spark.exe perftest --no-gpu
.\spark.exe perftest --profiles performance,efficient --csv profiles.csv
.\spark.exe powertest
.\spark.exe draintest
.\spark.exe stress --target p --seconds 30
.\spark.exe sustained bench --label baseline --minutes 30 --gemm
```

- `perftest` measures throughput with current settings by default. `--profiles` (or the older `--modes`) applies and compares named profiles. The GPU phases require WSL Ubuntu with CUDA PyTorch available at `/opt/bench/bin/python`. `--no-gpu` measures CPU throughput alone.
- `powertest` measures whole-system draw for idle, E-core, P-core and all-core load on battery. `draintest` compares idle battery drain and estimated runtime across profiles.
- `stress` loads all CPU cores (`--target all`, the default) or only the P cores (`p`) or E cores (`e`), for `--seconds` (default 30).
- `sustained bench` records a long run (30 minutes by default) with checkpoints at the start, 2, 5, 10, 15, 20 and 30 minutes and at the end. A checkpoint past the end of the run is left out. The `--gemm` workload uses the same WSL CUDA setup. [Sustained benchmark guide](SUSTAINED.md)

## Sustained performance, GPU voltage and Efficiency mode

`sustained` without a subcommand runs `sustained status`. [Sustained performance](SUSTAINED.md) · [GPU voltage capabilities](UNDERVOLT.md)

| Command | Result |
|---|---|
| `sustained status` | Platform, NVPCF health, live telemetry, bottleneck class and controller settings. |
| `sustained diag [--out file]` | Collect 10 s of telemetry and export diagnostics as a JSON file. |
| `sustained mode monitor\|oem\|experimental` | Choose the sustained mode. Experimental needs approval first. |
| `sustained approve --i-understand [--live]` | Approve experimental writes. Without `--live` they stay a dry run that only logs decisions. Without `--i-understand` it prints the approval text and does nothing. |
| `sustained revoke` | Withdraw the approval and turn the dry run back on. |
| `sustained stop` | Emergency stop: monitor only, approval withdrawn, dry run on. The tray app stops writing at its next sample. |
| `sustained guard [--warn C] [--suspend C] [--resume C] [--battery C] [--interval s] [--rate N/h] [--keepalive on\|off] [--charger W]` | Set the thermal guards, write pacing and charger pause, then print what is saved. Values are clamped to these ranges: suspend 85-95 °C, resume 75-90 °C (at least 3 °C under suspend), warning 80 °C to suspend, battery 40-50 °C, interval 30-900 s, charger 5-100 W (0 = off, the default). |
| `sustained watch [--minutes N]` | Run the controller in this console and record telemetry and events. Without `--minutes` it runs until Ctrl+C. |
| `sustained resend [--reason text]` | Re-send the thermal preset once now, with the same guards as the controller. |
| `sustained bench --label NAME [--minutes 30] [--gemm] [--cmd "..."] [--epp 0-100] [--out dir]` | Record a benchmark run. Give a workload with `--gemm`, `--cmd` or both. |
| `sustained compare summary1.json summary2.json ...` | Compare the summary files of earlier bench runs in one table. |
| `sustained replay telemetry.csv` | Run the classifier and a dry-run controller over recorded telemetry. |
| `undervolt probe` | Read-only GPU voltage, voltage-frequency curve and offset capability report. |
| `undervolt watch [--seconds N]` | Read-only: core voltage against clock and power for N seconds (30 by default), mapped onto the voltage-frequency curve. |
| `undervolt status` | The undervolt settings and what the driver supports. |
| `undervolt plan` | The step plan (0 to -50 mV) and what each step needs. It writes nothing. |
| `undervolt reset` | Reset to stock. On the current driver no offset is ever applied, so it only reports that. |
| `efficiency [list]` | Apps kept in Efficiency mode, and which of them are running. |
| `efficiency add NAME... \| remove NAME... \| suggest \| apply \| clear` | Edit the list, apply it now, or end it. `suggest` adds OneDrive and its sync service. |

## JSON output

`settings` commands always print one JSON object (see below). `update --json` and `undervolt probe --json` print JSON in place of text. No other command has a JSON mode.

## JSON settings for automation

Use `settings schema` to discover writable keys and values. `settings get` reads saved profiles, the last config write, live Windows values and tuning helper status.

```powershell
.\spark.exe settings schema
.\spark.exe settings get
'{"alwaysOnTop":true}' | .\spark.exe settings set
'{"stallAlerts":true}' | .\spark.exe settings set
'{"eppDc":65,"coolingDc":"active"}' | .\spark.exe settings set --profile Efficient
.\spark.exe settings apply Efficient
```

To make your own profile, copy an existing one under a new name, tune it, then apply it. `new` copies the current profile unless `--from` names another. Quote names with spaces.

```powershell
.\spark.exe settings new "Quiet desk" --from Efficient
'{"cpuFreqMaxAc":2400,"gpuMaxClockMHz":1200}' | .\spark.exe settings set --profile "Quiet desk"
.\spark.exe settings apply "Quiet desk"
```

Names are trimmed, can't be blank, can't start with `-`, are at most 40 characters and must differ from every other profile ignoring case. The tray menu lists a new profile straight away. The dashboard's cards show the first three profiles.

`settings delete NAME` removes a custom profile. It refuses Performance, Efficient and Battery Saver, and it refuses the profile in effect, so apply another profile first. AC and battery assignments that named the deleted profile move back to Efficient and Battery Saver.

Use `spark fan preset` to list the detected provider and its preset IDs. To save a preset in a profile for its next application, pipe a provider-qualified selection into the settings command. For example, this saves the HP Balanced preset to Efficient.

```powershell
'{"thermalPreset":{"providerId":"hp","presetId":"balanced"}}' | .\spark.exe settings set --profile Efficient
```

On an HP laptop other than the OmniBook X 14-ks the presets are experimental: `spark fan experimental` shows why, and `spark fan experimental on` opts in for that laptop model before anything is read or written. To change the active profile immediately on an HP laptop, use `spark fan preset hp:balanced`. Existing HP commands such as `spark fan mode balanced` and scripts using the `fanMode` setting remain available.

Pass a nonempty JSON object to `set` over standard input. Field names are case-sensitive and the patch updates the keys it contains. Saved profile edits take effect the next time the profile is applied. The tuning helper can also pick up a saved GPU cap or fan mode for the current profile on a scheduled run. `apply` applies the whole named profile, remembers it for the current power source and notifies the tray app in the same Windows session.

Each `settings` command returns one JSON object containing `schemaVersion`, `command`, `status` and `data`.

| Exit code | Meaning |
|---|---|
| 0 | Command succeeded or Task Scheduler accepted queued work. |
| 1 | Execution error. |
| 2 | Invalid input. |
| 3 | A profile apply skipped or failed one or more steps. |

Inspect `data.steps` after applying a profile. For a `queued` step, check `service status` for the eventual GPU or fan result. `settings get` reports the last recorded GPU cap request with its timestamp. Live HP firmware fan-mode readback requires elevation.
