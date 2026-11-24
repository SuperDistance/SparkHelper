# Add a firmware thermal preset provider

A thermal preset selects a laptop manufacturer's existing firmware mode, such as Quiet or Performance. SparkHelper discovers the available modes, shows them in Tuning & settings and the CLI, and can reapply a saved choice through the tuning helper. Providers ship in the regular SparkHelper build.

## Start with a device report

Run `spark probe` and `spark fan preset` on the laptop. In your PR describe the manufacturer, model or board, firmware version, and the interface used by the vendor. Include a sanitized example of the evidence your probe uses. A closely related laptop that lacks the interface makes a useful negative fixture. Remove serial numbers, UUIDs, usernames and personal paths.

## Implement the adapter

1. Add a class under `src/SparkHelper.Core/Platform` that implements `IThermalPresets`. The HP adapter is a working example of wrapping an existing firmware implementation.
2. Supply a stable provider ID and a catalog of preset IDs, display labels, an optional warning per preset, and a default preset ID present in the catalog. Choose IDs that can survive a label change. Describe measured effects in warnings and identify the hardware on which they were observed.
3. Implement a read-only presence probe. Match the interface, model and firmware restrictions that justify **this operation**. Probe failure and permission requirements should produce a useful unavailable result. Opening the settings window or listing presets must never change firmware.
4. Read the active preset as a catalog ID. Apply only catalog selections. Return a `ProfileApplyStep` with the existing `fanMode` step key, a result status and a message. Check the firmware response and, where supported, verify the readback. A request for the active mode should succeed without a redundant write. Define how the user returns to the firmware default.
5. Add the adapter to `ThermalPresetRegistry.BuiltIn`. The settings UI, CLI and scheduled helper consume the same registry. A write requires exactly one matching local provider and a recognized preset. Hardware-specific commands and values belong inside the adapter.

See the [provider contract and registry](../src/SparkHelper.Core/Platform/ThermalPresets.cs) and [HP adapter](../src/SparkHelper.Core/Platform/HpThermalPresets.cs).

## Exercise the contribution

Create a hardware-free fixture with a configurable probe, a simulated current preset and a record of attempted writes. Test discovery, preset selection, the default, failed readback, and refusal to write on unsupported hardware. Include a foreign selection with the same preset name to verify that provider IDs are respected. The fixture provider uses “Render cooling” and “Let firmware manage cooling” and is registered only in tests. [Test provider and contract tests](../tests/SparkHelper.Tests/ThermalPresetTests.cs)

Run the following from the repository root on Windows.

```powershell
dotnet build SparkHelper.slnx -c Release
dotnet test SparkHelper.slnx -c Release --no-build
dotnet run --project src/SparkHelper.Cli -c Release --no-build -- selftest
```

On the target laptop, list presets with `spark fan preset`, exercise one deliberate change, read it back, and restore the default. Record which operations needed elevation and which you verified on physical hardware. Check a profile switch and restore with the packaged helper if your provider supports that path.

## Saved settings and privileges

A saved selection consists of a provider ID and a preset ID. For example, `{"providerId":"hp","presetId":"quiet"}` identifies HP Quiet. An unset selection lets the local provider choose its default. An explicit selection for another provider stays in the profile and the thermal step is skipped. Legacy HP `FanMode` values continue to map to HP presets.

The helper resolves the selection again using the providers compiled into its own executable. Update the installed helper when testing a new provider. Sustained performance uses a separate provider because reasserting an active preset has different firmware requirements. [Helper installation and permissions](../SECURITY.md)

## Add a sustained-performance provider

The first implementation is `hp-n1x`. It recognizes a specific HP model, board, BIOS and DSDT. A laptop that supports normal HP presets can still be monitor-only for sustained performance. Use `spark sustained status` to see which provider was detected and why controls are available or disabled.

1. Implement `ISustainedProvider` and register it in `SustainedProviderRegistry.BuiltIn`. Give the operation a stable ID and an approval prompt that describes its effect and risks. A materially different recovery operation needs a new ID and fresh consent.
2. Make detection read-only. Return `Unsupported` for unrelated devices and `UnverifiedFirmware` for recognized hardware whose firmware has not been validated. The registry enables control only when exactly one provider matches and validates the machine. Include a positive identity fixture and nearby negative cases.
3. Supply the performance preset from your normal thermal provider. Define the behavior for an unset preset, reject foreign or unknown selections, and identify any preset that must block recovery. The helper reads the target from the active profile. The request carries the sustained provider ID and a reason.
4. Identify the SoC sensor and provide a fresh battery temperature in Celsius. Return a missing reading if a required sensor fails. Implement classification, decline detection and recovery verification against recorded telemetry. Return an inconclusive verdict when the trace cannot establish recovery. The controller owns consent, timing, temperature limits, cooldown and emergency stop.
5. Keep hardware writes inside `Reassert`. Verify the firmware response. Exercise the controller and helper dispatch with a fake backend first. On the target laptop, record the model, firmware, sensor sources, dry-run decisions and a supervised recovery with pre/post telemetry before marking the firmware validated.

The test provider detects a synthetic clock signature and verifies recovery from clock readback. Its tests cover foreign approvals and presets, ambiguous probes, missing or hot sensors, and failed writes. [Contract and registry](../src/SparkHelper.Core/Sustained/SustainedProviders.cs) · [HP provider](../src/SparkHelper.Core/Sustained/HpN1xSustainedProvider.cs) · [Test provider](../tests/SparkHelper.Tests/SustainedProviderTests.cs)

Update the tray, CLI and installed tuning helper together when testing a provider. Provider-aware requests use `sustained-provider-request.json`. Existing HP profiles and approvals continue to work on validated HP hardware. A different sustained provider requires its own approval. New telemetry CSVs record the provider ID for offline replay. Older recordings use the original HP policy.
