# Add support for your laptop

SparkHelper's laptop-specific code lives in **built-in providers**: small classes compiled into the regular build. A provider is the only place that knows a vendor's firmware interface. The dashboard, the CLI and the elevated tuning helper all reach firmware through the same two registries, so adding a laptop means adding classes and one line per registry.

There are two kinds, and most laptops need only the first:

| Provider | Interface | What it adds |
|---|---|---|
| Thermal presets | `IThermalPresets` | The firmware's own modes (Quiet, Performance, …) in **Tuning & settings**, `spark fan preset` and profiles. |
| Sustained performance | `ISustainedProvider` | A guarded controller that re-sends a preset when the firmware lets the power budget decline. Add one only if you measured that behaviour. |

Providers are compiled in on purpose. The tuning helper runs elevated, so SparkHelper never loads a DLL, script or firmware command from a file a normal process can write. A profile can name a preset ID; it cannot supply code. [Security model](../SECURITY.md)

**Start from the worked example.** [`ExampleLaptopProviders.cs`](https://github.com/SuperDistance/SparkHelper/blob/main/tests/SparkHelper.Tests/Examples/ExampleLaptopProviders.cs) implements both interfaces for a laptop that does not exist, with a comment on every member. It is part of the test project, so it always compiles against the current interfaces, and [`LaptopProviderExampleTests`](https://github.com/SuperDistance/SparkHelper/blob/main/tests/SparkHelper.Tests/PlatformGatingTests.cs) checks the rules below on it. Copy it, then replace the firmware calls and the numbers with yours.

## What every provider has to keep

1. **Present is not validated.** A firmware interface existing says nothing about what its values do on another model. `IsPresent` answers only "is the interface there". `Unvalidated(identity)` returns null only on the exact model you measured; anywhere else it returns a sentence naming that model, and the registry then treats your provider as **experimental**: nothing is read or written until the user opts in for that laptop.
2. **Detection never touches firmware.** `IsPresent`, `Unvalidated` and `Probe` are read-only and need no administrator rights. Opening a window or listing presets must not change anything.
3. **Decide from the identity.** `PlatformIdentity` carries the maker, model, board, BIOS version, OS, architecture and the firmware interfaces found. Decide from it alone, so a test can describe any laptop without hardware.
4. **Verify writes.** Write, read back, and report `Failed` when the read-back differs. A request for the mode already active succeeds without a write (`Unchanged: true`).
5. **Say why.** An unsupported or refused result names the part that did not match. The user sees that sentence in the app and in `spark sustained status`.

## Start with a device report

Run `spark probe` and `spark fan preset` on the laptop. In your PR describe the maker, model, board, firmware version and the vendor interface you use, with a sanitized example of the evidence your detection relies on. A closely related laptop that lacks the interface makes a useful negative fixture. Remove serial numbers, UUIDs, usernames and personal paths.

## Add thermal presets

1. **Register the firmware interface.** Give it an ID and add one line with a presence check to [`FirmwareInterfaces.Probes`](https://github.com/SuperDistance/SparkHelper/blob/main/src/SparkHelper.Core/Platform/FirmwareInterfaces.cs). `PlatformIdentity.Has(id)` then answers for it.
2. **Add the provider.** Create a class under `src/SparkHelper.Core/Platform` that implements `IThermalPresets`:
   - `Description`: a stable provider ID and the catalog of presets (ID, label, optional warning) with a default that is in the catalog. `config.json` stores the IDs, so never rename one. Put measured effects in the warning and say which hardware they were measured on.
   - `IsPresent` and `Unvalidated`: see rules 1–3.
   - `ReadCurrentId`: the active preset as a catalog ID, or null when the firmware does not answer.
   - `Apply`: write one catalog preset and return a `ProfileApplyStep` with the `fanMode` key (rule 4).
   - `ParseAlias` (optional): extra words the CLI accepts.
3. **Register the provider** in [`ThermalPresetRegistry.BuiltIn`](https://github.com/SuperDistance/SparkHelper/blob/main/src/SparkHelper.Core/Platform/ThermalPresets.cs). A write needs exactly one provider present, a recognized preset, and either a validated laptop or the user's opt-in.
4. **Tuned profiles (optional).** Built-in profiles with CPU and GPU clock caps are used only on the laptop they were measured on; every other laptop starts with generic profiles and auto-switch off. To ship tuned profiles for your model, add a case to `ModeProfile.TunedFor` in [`AppConfig.cs`](https://github.com/SuperDistance/SparkHelper/blob/main/src/SparkHelper.Core/Config/AppConfig.cs) and include comparable `spark perftest` runs in the PR.

The HP implementation is [`HpThermalPresets.cs`](https://github.com/SuperDistance/SparkHelper/blob/main/src/SparkHelper.Core/Platform/HpThermalPresets.cs) with the model check in [`HpOmniBookX14.cs`](https://github.com/SuperDistance/SparkHelper/blob/main/src/SparkHelper.Core/Platform/HpOmniBookX14.cs).

## Test it

Write a hardware-free fixture: a configurable presence check, a simulated current preset and a count of reads and writes. Cover discovery, preset selection, the default, a failed read-back, and these two:

- on a model you did not validate, nothing is read or written until the opt-in (and the opt-in for one model enables nothing on another);
- a selection saved for another provider with the same preset name is not applied.

[`PlatformGatingTests.cs`](https://github.com/SuperDistance/SparkHelper/blob/main/tests/SparkHelper.Tests/PlatformGatingTests.cs) shows both for HP and for the example; [`ThermalPresetTests.cs`](https://github.com/SuperDistance/SparkHelper/blob/main/tests/SparkHelper.Tests/ThermalPresetTests.cs) covers the registry.

Run from the repository root on Windows:

```powershell
dotnet build SparkHelper.slnx -c Release
dotnet test SparkHelper.slnx -c Release --no-build
dotnet run --project src/SparkHelper.Cli -c Release --no-build -- selftest
```

On the laptop itself: list presets with `spark fan preset`, make one deliberate change, read it back, and restore the default. Check a profile switch and **Restore Windows defaults** with the packaged helper. Record which steps needed elevation and which you verified on physical hardware.

## Saved settings and privileges

A saved selection is a provider ID and a preset ID, for example `{"providerId":"hp","presetId":"quiet"}`. An unset selection lets the local provider use its default. A selection for another provider stays in the profile and the thermal step is skipped with a message. Legacy HP `FanMode` values still map to HP presets.

The opt-in for an unvalidated laptop is `ExperimentalThermalPresets` in `config.json`: the provider ID, maker, model and board it was given for. It is set from **Tuning & settings → Display & fan → Enable (experimental)…** or `spark fan experimental on`, and a config copied to another model enables nothing there.

The helper resolves the selection again with the providers compiled into its own executable, so update the installed helper when you test a new provider.

## Add a sustained-performance provider

The first implementation is `hp-n1x`. It recognizes one HP model, board, BIOS and ACPI table. A laptop with working thermal presets can still be monitor-only for sustained performance. `spark sustained status` shows which provider was detected and why controls are available or not.

1. Implement `ISustainedProvider` and add it to [`SustainedProviderRegistry.BuiltIn`](https://github.com/SuperDistance/SparkHelper/blob/main/src/SparkHelper.Core/Sustained/SustainedProviders.cs). Give the operation a stable ID and an `ApprovalText` that says what is written, how often, and what it costs the user (heat, noise). A materially different operation needs a new ID and fresh consent.
2. `Probe(identity)` returns `Unsupported` for another laptop (say which part did not match), `UnverifiedFirmware` for the right model with firmware you did not check, and `Validated` only for firmware on which you reproduced both the decline and the recovery. Control is enabled only when exactly one provider validates the machine. When no provider matches, the user sees each provider's reason.
3. `PerformancePreset` must be a preset of your own thermal provider. Define what an unset preset means, refuse foreign or unknown selections, and refuse any preset that limits power.
4. Name the SoC temperature zone and return a fresh battery temperature in °C. The elevated side refuses to write without both, so return null when a sensor fails; never guess.
5. Implement `Classify`, `DetectDecline` and `Verify` against recorded telemetry. Return an inconclusive verdict (null) when a trace cannot tell recovery from noise: three failed verdicts in a row stop the controller. The controller owns consent, timing, temperature limits, cooldown and the emergency stop.
6. Keep the hardware write inside `Reassert` and check the firmware's answer. Exercise the controller and the helper dispatch with a fake backend first. On the laptop, record the model, firmware, sensor sources, dry-run decisions and one supervised recovery with before/after telemetry before you mark firmware as validated.

Recorded telemetry CSVs carry the provider ID, so `spark sustained replay` re-runs a recording through your provider offline. Recordings are welcome as test evidence in a PR.

[Contract and registry](https://github.com/SuperDistance/SparkHelper/blob/main/src/SparkHelper.Core/Sustained/SustainedProviders.cs) · [HP provider](https://github.com/SuperDistance/SparkHelper/blob/main/src/SparkHelper.Core/Sustained/HpN1xSustainedProvider.cs) · [How the HP behaviour was established](SUSTAINED.md)
