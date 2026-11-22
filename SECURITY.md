# Security

## Reporting a vulnerability

Please **do not open a public issue**. Use GitHub's private vulnerability reporting
(Security › Report a vulnerability) on this repository. You will get an acknowledgement within a week.

## Privileged components

SparkHelper runs as the normal user except for one optional component:

| Component | Privilege | Hardening |
|---|---|---|
| `C:\Program Files\SparkHelper\spark.exe` | run elevated by the task below | Installed by an explicit UAC-approved action; folder inherits Program Files ACLs (users: read/execute only) so the elevated binary cannot be replaced by a normal process. |
| Task `\SparkHelper\ApplyTuning` | highest privileges, current user, interactive token | Triggers: logon, resume, AC/battery change, on demand. Action is fixed (`spark.exe apply-tuning`); it reads the current profile from `%APPDATA%\SparkHelper\config.json` and only applies Windows power settings and a GPU clock range clamped to the driver's limits. |
| UAC prompts | elevation on demand | Only for: installing/removing the helper, GPU clock cap without the helper. |

Known trade-off (shared with similar tools): a process running as the same user can edit `config.json` and so choose
which *valid* profile the helper applies. It cannot run arbitrary code elevated.

## Supply chain

- Releases are built by GitHub Actions from tagged commits; `SHA256SUMS.txt` is attached to every release.
- No third-party runtime dependencies besides Microsoft's `System.Management`.
