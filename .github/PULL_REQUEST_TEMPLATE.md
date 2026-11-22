## What and why

## How it was tested
- Device / driver / Windows build:
- Commands run (`spark selftest`, `spark probe`, `spark perftest`, …):

## Checklist
- [ ] Vendor-neutral (NVIDIA driver / Windows interfaces only)
- [ ] Capability is probed at runtime and degrades gracefully
- [ ] Reversible via *Restore Windows defaults* (if it changes system state)
- [ ] `spark selftest` passes; new parsing/planning logic has a selftest check
- [ ] CHANGELOG.md updated
