# Security

## Reporting a vulnerability

Please **do not open a public issue**. Use GitHub's private vulnerability reporting
(Security › Report a vulnerability) on this repository. You will get an acknowledgement within a week.

## Privileged components

SparkHelper runs as the normal user except for one optional component:

| Component | Privilege | Hardening |
|---|---|---|
| `C:\Program Files\SparkHelper\spark.exe` | run elevated by the task below | Installed by an explicit UAC-approved action; folder inherits Program Files ACLs (users: read/execute only) so the elevated binary cannot be replaced by a normal process. |
| Task `\SparkHelper\ApplyTuning` | highest privileges, current user, S4U (runs whether or not you are signed in; no password stored; non-interactive, so no window) | Triggers: logon, resume, AC/battery change, on demand. Action is fixed (`spark.exe apply-tuning`); it reads the current profile from `%APPDATA%\SparkHelper\config.json` and only applies Windows power settings, a GPU clock range clamped to the driver's limits and the firmware thermal preset of the one built-in provider that matches the laptop (validated on the HP OmniBook X 14-ks; on any other model only after the user's opt-in). With the opt-in Experimental sustained-performance mode it may also re-send the active profile’s thermal preset through its validated OEM provider when `%APPDATA%\SparkHelper\sustained-provider-request.json` asks; it verifies the request age (≤ 90 s), provider ID, mode, provider-specific approval, dry run, firmware compatibility, AC power, active profile, fresh temperatures and its own rate limit and the request cannot choose the value ([docs/SUSTAINED.md](docs/SUSTAINED.md)). |
| UAC prompts | elevation on demand | Only for: installing/removing the helper, GPU clock cap without the helper. |

A process running as the same user can edit `config.json` and choose which profile the helper applies. The scheduled
task starts a fixed executable with a fixed command. Treat the config and sustained-performance request as untrusted
inputs when adding helper features.

For a normal firmware preset, the helper identifies a single local provider from its compiled-in registry and validates the saved preset ID against that provider's catalog. A profile file can name a preset. It cannot supply a DLL, script, firmware command or register address. On a model the provider was not validated on, the helper makes no firmware call unless `config.json` holds the opt-in for exactly that provider, maker, model and board. The sustained-performance provider independently validates the board and firmware before a repeated write.

## Supply chain

- The release workflow builds a draft from a version tag and attaches the ZIPs and `SHA256SUMS.txt`.
- The in-app updater installs only after a click in its window. It reads the latest release from `api.github.com`, downloads only from `https://github.com/SuperDistance/SparkHelper/releases/download/`, and installs a ZIP only when its SHA-256 matches the checksum the release publishes (GitHub's asset digest, otherwise `SHA256SUMS.txt`). It runs without elevation, writes only to the app's own folder and doesn't touch the tuning helper. The checksum comes from the same release as the ZIP, so it guards against a damaged or swapped download, not against a compromised GitHub account; the executables aren't code-signed.
- No third-party runtime dependencies besides Microsoft's `System.Management`.
