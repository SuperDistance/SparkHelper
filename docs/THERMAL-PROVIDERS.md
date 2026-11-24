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

The helper resolves the selection again using the providers compiled into its own executable. Update the installed helper when testing a new provider. The existing HP battery-temperature reader and experimental sustained-performance controller have separate hardware requirements. Adding presets to a laptop grants access only to normal preset operations. [Helper installation and permissions](../SECURITY.md)
