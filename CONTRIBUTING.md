# Contributing

SparkHelper was built and measured on one laptop. The contributions that help most are the ones only you can make: support for your laptop's firmware, and measurements from your machine. Fixes and feature proposals are welcome too. [Compatibility](docs/COMPATIBILITY.md) · [Research and roadmap](docs/RESEARCH.md#5-roadmap)

## Reporting problems

On the project's GitHub page, choose **Issues → New issue → Bug report**. Describe the steps, what you expected and what happened. For hardware or startup issues, add the details you know about your laptop, installed versions, power source and tuning helper. If SparkHelper starts, include relevant output from the commands below. If it fails to start, include the exact error and which ZIP you extracted. [Bug report form](../../issues/new?template=bug_report.yml)

For tuning problems, `spark service status` prints the helper's latest results. Look for matching lines in `%APPDATA%\SparkHelper\logs\tuning-helper.log`. Review anything you post for usernames, personal paths or identifiers. Use the private reporting process for vulnerabilities. [Security policy](SECURITY.md)

## Device reports

From the extracted folder, run these commands in PowerShell. Paste the version and probe output or relevant error into **Issues → New issue → Device report** on GitHub. Add `tune` and `sustained status` output if available and note which features you tried. [Device report form](../../issues/new?template=device_report.yml)

```powershell
.\spark.exe --version
.\spark.exe probe
.\spark.exe tune
.\spark.exe sustained status
```

If you are comparing profiles, include `spark perftest` results and record your power source, charger wattage and benchmark flags. `spark powertest` uses the battery gauge to measure system draw on battery. GPU benchmark phases use WSL Ubuntu with CUDA PyTorch at `/opt/bench/bin/python`. Pass `--no-gpu` to `perftest` for a CPU-only run. [CLI examples](docs/CLI.md)

## Share your measurements

Numbers from a second laptop, firmware or charger tell us more than another run on ours. Open a device report and attach what you have. [Device report form](../../issues/new?template=device_report.yml)

- **Profiles.** `spark perftest --profiles performance,efficient` compares profiles under load, and `spark powertest` measures system draw on battery.
- **Does your firmware lower its power budget?** Run a steady GPU load for 30 minutes and watch GPU watts: `spark sustained bench --label baseline --minutes 30 --gemm` (needs WSL with CUDA PyTorch), or the **Load test** in the Sustained performance window, which needs nothing extra. A drop that comes while the temperature falls is the firmware's policy. Attach the summary file the bench writes.
- **With and without sustained performance.** On a laptop with a validated provider, run the same load once in **Monitor only** and once in **Experimental**, each for at least 20 minutes, and compare with `spark sustained compare`. Start both the same time after a profile write: a run that starts within about 8 minutes of one gets part of the budget for free.
- **LLM runs.** Tokens per second with the GPU's watts and clock logged beside them. We use [Basalt](https://github.com/SuperDistance/basalt-rtx-spark) as the engine; any engine is fine if you name it, the model, the quantisation and the prompt lengths.

Say which model, board, BIOS and NVIDIA driver you have, whether you were on AC or battery, the charger's wattage and roughly how warm the room was. Remove serial numbers, user names and personal paths before you post.

## Add support for your laptop

Implementations for other makers' firmware are the contribution this project needs most: today only the HP OmniBook X 14-ks has one. Laptop-specific code lives in built-in providers: one class for the firmware's thermal presets, and optionally one for sustained performance. Adding a laptop means adding those classes and one line per registry. Start from the worked example in `tests/SparkHelper.Tests/Examples/ExampleLaptopProviders.cs`, which compiles and is tested on every build. [Provider guide](docs/THERMAL-PROVIDERS.md)

A provider's values count as validated only on the exact model you measured. On any other model the same interface is experimental and stays off until the user opts in. Please keep it that way: say in the PR which model, board and firmware you tested on. [Sustained provider steps](docs/THERMAL-PROVIDERS.md#add-a-sustained-performance-provider)

## Development

Use the .NET 10 SDK that matches your machine's Windows architecture (x64 or Arm64). From the repository root, run the same build, unit tests and CLI self-test used in CI. The self-test uses sample parsing and planning data and can run without an RTX Spark device. [Microsoft .NET downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

```powershell
dotnet build SparkHelper.slnx -c Release
dotnet test SparkHelper.slnx -c Release --no-build
dotnet run --project src/SparkHelper.Cli -c Release --no-build -- selftest
```

On a Windows Arm64 RTX Spark machine, use `dotnet run --project src/SparkHelper.App` for the tray app and `dotnet run --project src/SparkHelper.Cli -- status` for live diagnostics. Use `./build/release.ps1` on Arm64 to build the portable ZIPs. The tuning helper installs from the packaged single-file `spark.exe`.

Build outputs go to `./artifacts`, or to `%LOCALAPPDATA%\SparkHelper-dev\artifacts` when the checkout is inside OneDrive (so builds are not uploaded); releases likewise go to `dist/` or `%LOCALAPPDATA%\SparkHelper-dev\dist`. Prefer a checkout outside OneDrive: git deletes a lock file on almost every command, and OneDrive rescans its whole folder after each delete. For a checkout that has to stay there, `git init --separate-git-dir C:\Users\you\source\SparkHelper.git` moves the git data out. If long paths are disabled, set `$env:SPARKHELPER_ARTIFACTS = 'C:\shb'` to use a short build output directory. Native calls live in `src/SparkHelper.Core/Native`. Keep the Arm64 ABI in mind when editing interop, especially the `ref Guid` parameter to `PowerSetActiveOverlayScheme`. [Architecture](docs/ARCHITECTURE.md)

### Testing the updater

Debug builds can take releases from a server on your own machine instead of GitHub, so the whole update flow can be tested without publishing anything. Release builds ignore the variable.

1. Serve a folder with `latest.json` (the shape of GitHub's `releases/latest` answer, with `browser_download_url`s under `http://127.0.0.1:PORT/download/`) and the ZIP plus `SHA256SUMS.txt` under `download/<tag>/`, for example with `python -m http.server PORT --bind 127.0.0.1`.
2. Start a Debug build with `SPARKHELPER_UPDATE_TEST_BASE=http://127.0.0.1:PORT` set. Only loopback addresses are accepted.
3. Open the update window (`SparkHelper.exe --update`) and install. A wrong line in `SHA256SUMS.txt` must leave the install untouched.

## Pull requests

- Probe hardware capabilities before using them. Keep shared controls on NVIDIA and Windows interfaces, and put anything tied to one vendor, model or firmware in a built-in provider. A firmware interface being present is not enough to write to it: values measured on one model are experimental on every other. [What runs where](docs/COMPATIBILITY.md)
- Use reversible settings changes and keep privileged actions behind the tuning helper or a specific UAC action. Add a config migration in `AppConfig.Load` when the saved shape or defaults require it.
- Add coverage for new parsing or planning behavior. Include the device, driver version and what you ran. For changes to profile defaults, include comparable `spark perftest` measurements.
- Keep pull requests focused. Contributions to MIT-licensed parts of SparkHelper are under the project's [MIT license](LICENSE). Follow the [Code of Conduct](CODE_OF_CONDUCT.md).
