# Contributing

Thanks for helping! The most valuable contributions right now:

1. **Device reports** — run `spark probe` and `spark tune` on your RTX Spark laptop and open a
   [device report](../../issues/new?template=device_report.yml). This is how the compatibility table grows.
2. **Measurements** — `spark perftest` / `spark powertest` results for other machines help tune the default profiles.
3. **Bug fixes and features** — see the roadmap in [docs/RESEARCH.md](docs/RESEARCH.md#5-roadmap) and open issues.

## Ground rules

- **Vendor-neutral only.** Use NVIDIA driver interfaces (NVML/NVAPI) and documented Windows APIs. No OEM-specific code,
  no kernel drivers, no reverse-engineered firmware writes.
- **Probe before use.** New hardware features must be detected at runtime and degrade gracefully.
- **Reversible and least-privilege.** Anything that changes system state must be undoable via *Restore Windows defaults*;
  anything needing admin goes through the tuning helper or an explicit UAC prompt.
- **Measure.** Changes to profile defaults need `spark perftest` numbers in the PR.

## Development

```
dotnet build SparkHelper.slnx
dotnet run --project src/SparkHelper.Cli -- selftest
dotnet run --project src/SparkHelper.Cli -- status
```

- Target: `net10.0-windows`, `win-arm64`. Native calls live in `src/SparkHelper.Core/Native`.
- Keep ARM64 ABI in mind: e.g. `PowerSetActiveOverlayScheme` takes `ref Guid` (by-value works only on x64).
- Add a `spark selftest` check for any parsing or planning logic.
- Config shape changes need a `ConfigVersion` migration in `AppConfig.Load`.

## Pull requests

Small, focused PRs with a clear description and test notes (device, driver version, what you ran). By contributing you
agree that your contribution is licensed under the project's license.

Please follow the [Code of Conduct](CODE_OF_CONDUCT.md).
