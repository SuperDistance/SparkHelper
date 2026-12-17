using SparkHelper.Core.Diagnostics;

namespace SparkHelper.Cli;

/// <summary>The text of 'spark help' and the answer to a command it does not know.</summary>
internal static class CliHelp
{
    /// <summary>Every command in 'spark help'. "apply-tuning" is left out on purpose: the scheduled task runs it, people do not.</summary>
    internal static readonly string[] Commands = ["status", "monitor", "mode", "profile", "cpu", "lid", "battery-boost", "memory", "probe", "fan", "stress", "load", "powertest", "perftest",
        "draintest", "events", "tune", "service", "auto", "gpu-clock", "restore", "selftest", "help", "settings", "sustained", "undervolt", "efficiency", "update"];

    internal static string UnknownCommand(string name)
    {
        string hint = CliText.Suggest(name, Commands) is string near ? $" Did you mean 'spark {near}'?" : "";
        return $"Unknown command '{name}'.{hint} Run 'spark help' for the list of commands.";
    }

    internal static string Text() => ("""
SparkHelper CLI (RTX Spark / Windows on ARM)

  spark --version                      show the build version for a device or bug report
  spark help [command]                 this list, or only one command's lines (also: spark <command> --help)
  spark selftest                       run built-in checks without touching hardware
  spark update [--json]                compare this build with the latest release on GitHub (installs nothing)
  spark status                         one-shot sensors, power settings and memory split
  spark settings schema|get            JSON settings contract or saved profiles and live Windows values
  spark settings set [--profile NAME]  save a JSON settings patch from stdin
  spark settings apply NAME            apply a saved profile and report outcomes as JSON
  spark settings new NAME [--from PROFILE]
                                       copy a profile (the current one by default) under a new name
  spark settings delete NAME           delete a custom profile; built-ins and the profile in effect stay
  spark monitor [--interval ms] [--csv file] [--duration s]
  spark mode [performance|efficient|"battery saver"|<custom>]   list profiles or apply one (alias: spark profile)
  spark cpu [--max N] [--dc N] [--boost <mode>] [--freq-max MHz] [--freq-max-dc MHz] [--epp 0-100] [--epp-dc 0-100]
            CPU max state %, boost, frequency cap (0 = none), energy/performance preference (0 = perf)
            boost modes: Disabled Enabled Aggressive EfficientEnabled EfficientAggressive
  spark lid [nothing|sleep|hibernate|shutdown] [--ac-only]
  spark battery-boost [on|off]         NVIDIA Battery Boost (via the NVIDIA app MCP server)
  spark memory                         unified memory split + what-if table
  spark memory plan --preset gaming | --llm 70 --bits 4 --ctx 32 | --gpu-gb 40 [--os-gb N]
                                       recommend a GPU/RAM split for a workload
  spark probe                          which hardware interfaces this machine exposes
  spark fan [status]                   Windows cooling policy and firmware thermal preset readback
  spark fan preset                     list supported firmware thermal presets
  spark fan preset [<provider-id>:]<preset-id>
                                       save and apply a firmware thermal preset to the current profile
  spark fan mode performance|balanced|cool|quiet|adaptive
                                       legacy aliases for the HP firmware thermal presets
  spark fan experimental [on|off]      firmware presets on a laptop model they were not validated on (off by default)
  spark fan policy ac|battery active|passive|default
                                       set cooling policy for the current SparkHelper profile
  spark fan trace [--seconds N | --etl file] [--csv file]
                                       capture ACPI fan RPM events (elevated) or read an existing trace
  spark load [cpu|gpu|gpumem|both|idle] [--seconds N] [--cool-to C]
                                       full load on all CPU cores, the GPU, or both (default both, 60 s), with power,
                                       clocks, temperature and throughput every 5 s and averages at the end;
                                       gpumem makes the GPU copy 2 GB of buffers instead of computing: a load limited
                                       by memory traffic, like text generation with a local model;
                                       idle takes the same readings without a load, --cool-to waits (up to 3 min)
                                       until the SoC is at or below C before it starts
  spark stress [--target all|p|e] [--seconds N]
  spark powertest [--seconds N]        on battery: idle / E / P / all-core system watts
  spark tune                           what can be tuned on this GPU/driver/CPU (NVML + NVAPI + CPPC)
  spark auto [on|off] [--ac <profile>] [--battery <profile>]
                                       switch profile automatically on AC / battery (picking a profile
                                       manually also sets it for the current power source)
  spark service install|uninstall|status
                                       tuning helper: applies GPU caps and thermal presets at logon/resume and on
                                       profile switch without UAC (one-time UAC to install)
  spark gpu-clock --max MHz [--min MHz] | --reset
                                       lock GPU clock range (power/undervolt-like cap; UAC; until reboot)
  spark perftest [--profiles performance,efficient] [--seconds N] [--no-gpu] [--csv file]
                                       measure the current settings by default, or compare named profiles
                                       CPU-only, GPU-only (WSL PyTorch), and combined throughput
  spark draintest [--seconds 60] [--profiles "battery saver,efficient,performance"]
                                       on battery: idle drain and estimated runtime per profile
  spark events [--hours 24]            display-driver stalls (live kernel dumps) and what preceded them
  spark restore                        restore the Windows settings captured on first run
""" + Environment.NewLine + SustainedCommand.Help + Environment.NewLine + UndervoltCommand.Help + Environment.NewLine + EfficiencyCommand.Help);
}
