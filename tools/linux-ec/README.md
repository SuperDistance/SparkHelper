# EC exploration from a Linux USB stick

Goal: find out how the HP OmniBook X 14 (RTX Spark N1X) embedded controller drives the fan. That means **real fan RPM
for each HP fan table**, and which EC registers hold fan targets, temperatures and power limits. Windows can't show any
of this.

`hp_ec_ffa.ko` reaches the EC through the same FF-A service the laptop's ACPI firmware uses (DSDT `\_SB.FFA0`, service
`884a63a0-3285-4120-83aa-eec008a0a546`: `0x13` read, `0x12` write, EC RAM at `0x06000000 + offset`).

| Mode | What it can do |
|---|---|
| default (read-only) | read EC RAM in `ranges` (default `0x000-0x0ff,0x300-0x3ff,0x500-0x5ff`) and fan RPM at `0x530`. Never reads the mailbox (0x600–0x6FF) or handshake bytes (0x440–0x44F). |
| `allow_write=1` | **fanmode**: replays the BIOS's own fan-table switch (`\_SB.WMID.STPS`: mailbox command 0x0E → EC register 0x95, only the six values the BIOS uses). **poke**: single bytes, only inside `write_ranges` (empty by default); originals restored on `restore` and on unload. |

Built and checked on 2026-11-22 against Ubuntu 26.04's kernel headers (7.0.0-30 and 7.0.0-44, `W=1` clean).
The repository ships the source only: a kernel module has to match the running kernel, so build it in the live session
with `make` (the live-session commands below install the compiler and headers, which needs a network connection). The
result is `hp_ec_ffa.ko`.

## Risks, and what you do yourself

- **Warning: writing to the embedded controller can leave a laptop unbootable and may void your warranty.** The EC runs
  the fan, power and battery logic. A wrong write can stop the laptop from starting, and there may be no way to undo it
  without the maker's service. The default mode only reads. Load the module with `allow_write=1` only if you accept
  that risk, and use `poke` only on bytes you have analysed. Everything here is provided as is, with no warranty.

- **BitLocker:** turning Secure Boot off changes the boot measurements, so Windows asks for the recovery key unless
  BitLocker is suspended first (steps 1–2).
- **Linux on N1X laptops is community-only.** The public Linux reports for the HP OmniBook X 14 so far describe the GPU
  power decline (NVIDIA/open-gpu-kernel-modules issue 1521, see
  [Sustained performance, section 1](../../docs/SUSTAINED.md#1-what-is-verified-where)). We know of no public report
  of reading the EC on this laptop, which is what this folder is for. The stick may not boot or may show only part of
  the RAM. Neither matters here. Bring a USB keyboard in case the built-in one doesn't work.
- **Fan-table switching** uses the BIOS's exact sequence and values, the same thing SparkHelper does through HP's WMI
  in Windows. `ec_control.sh` stops the load and switches to the Performance table if any sensor reaches 95 °C. It
  always ends on Performance.
- **poke** writes arbitrary EC RAM bytes. Keep `write_ranges` empty in the first session. Use it only for specific
  bytes after the first capture has been analyzed.

## Steps

**In Windows (admin terminal):**
1. Save the BitLocker recovery key off this laptop: `manage-bde -protectors -get C:`
   (or https://account.microsoft.com/devices/recoverykey).
2. Suspend BitLocker for two restarts: `manage-bde -protectors -disable C: -RebootCount 2`
3. Write `ubuntu-26.04.1-desktop-arm64.iso` (https://cdimage.ubuntu.com/releases/26.04.1/release/) to a USB stick with
   Rufus or similar. Copy this whole `tools/linux-ec` folder to a second stick or partition.

**In HP firmware (power on, press F10):**
4. Security → Secure Boot Configuration → disable Secure Boot.
5. Power on, press F9, pick the USB stick, choose "Try Ubuntu". If the screen stays black, press `e` in GRUB and add
   `nomodeset` to the `linux` line.

**In the Ubuntu live session (Terminal):**
```sh
uname -r                                   # tested with 7.0.0-30-generic
sudo modprobe ffa-core; ls /sys/bus/arm_ffa/devices/
cp -r /media/$USER/<stick>/linux-ec ~/linux-ec && cd ~/linux-ec    # build on the live session's disk, not on the stick
sudo apt update && sudo apt install -y build-essential linux-headers-$(uname -r)
make                                       # builds hp_ec_ffa.ko for the running kernel
sudo insmod hp_ec_ffa.ko && sudo dmesg | grep hp_ec_ffa
sudo cat /sys/kernel/debug/hp_ec/rpm       # live fan RPM

# 1) read-only capture (~6 min)
sudo ./ec_log.sh /media/$USER/<stick>/ec-run-1

# 2) fan-table experiment (~10 min): reload with writes enabled
sudo rmmod hp_ec_ffa
sudo insmod hp_ec_ffa.ko allow_write=1
sudo ./ec_control.sh /media/$USER/<stick>/ec-control-1

sudo dmesg > /media/$USER/<stick>/dmesg.txt
```
If `insmod` says *no FF-A partition with EC uuid*, stop. Copy `dmesg.txt` (it lists every FF-A partition) and bring
it back; the UUID or service exposure is the next thing to fix.

**Back in Windows:**
6. Re-enable Secure Boot in F10, then boot Windows (BitLocker resumes after the counted restarts).
7. Put the `ec-run-1`, `ec-control-1` folders and `dmesg.txt` into this project. Run
   `python3 tools/linux-ec/analyze.py <folder>`. It prints fan RPM for each fan table, the bytes that change between
   tables, and the bytes that track RPM and temperature.

## Session 2 (after analysis)

If a fan target/duty byte is identified (for example at 0x5xx), test it with a volatile override:
```sh
sudo insmod hp_ec_ffa.ko allow_write=1 write_ranges=0x5b0-0x5b0
echo "0x5b0 0xc0" | sudo tee /sys/kernel/debug/hp_ec/poke     # watch /sys/kernel/debug/hp_ec/rpm
echo 1 | sudo tee /sys/kernel/debug/hp_ec/restore             # put it back (also happens on rmmod and reboot)
```

## Licence

`hp_ec_ffa.c` is a Linux kernel module and is licensed GPL-2.0 (see its SPDX line and `MODULE_LICENSE`). The rest of
the repository is under the MIT licence in the top-level `LICENSE` file.
