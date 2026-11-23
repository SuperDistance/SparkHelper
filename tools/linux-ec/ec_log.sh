#!/bin/sh
# Read-only EC capture: idle -> CPU load -> cooldown, one sample per second.
# usage: sudo ./ec_log.sh [OUTDIR] [IDLE_S] [LOAD_S] [COOL_S]
set -eu
OUT=${1:-./ec-run-$(date +%Y%m%d-%H%M%S)}
IDLE=${2:-60}; LOAD=${3:-150}; COOL=${4:-150}
D=/sys/kernel/debug/hp_ec
[ -r "$D/csv" ] || { echo "hp_ec_ffa is not loaded (sudo insmod hp_ec_ffa.ko)"; exit 1; }
mkdir -p "$OUT"
uname -a > "$OUT/system.txt"
cat /sys/module/hp_ec_ffa/parameters/ranges > "$OUT/ranges.txt"
for z in /sys/class/thermal/thermal_zone*; do echo "$(basename "$z") $(cat "$z/type")"; done > "$OUT/thermal-zones.txt"
cat "$D/dump" > "$OUT/dump-start.txt"
echo "phase,epoch,rpm,ec_hex,temps_mC" > "$OUT/ec.csv"

sample() {
	t=$(cat /sys/class/thermal/thermal_zone*/temp 2>/dev/null | tr '\n' ' ')
	printf '%s,%s,%s,%s\n' "$1" "$(date +%s.%N)" "$(cat "$D/csv")" "$t" >> "$OUT/ec.csv"
}
phase() { i=0; while [ "$i" -lt "$2" ]; do sample "$1"; sleep 1; i=$((i + 1)); done; echo "phase $1 done (rpm now $(cat $D/rpm))"; }

phase idle "$IDLE"
PIDS=""
if command -v stress-ng >/dev/null 2>&1; then
	stress-ng --cpu 0 --timeout "${LOAD}s" >/dev/null 2>&1 & PIDS=$!
else
	n=$(nproc); while [ "$n" -gt 0 ]; do sh -c 'while :; do :; done' & PIDS="$PIDS $!"; n=$((n - 1)); done
fi
trap 'kill $PIDS 2>/dev/null || true' EXIT INT TERM
phase load "$LOAD"
kill $PIDS 2>/dev/null || true
phase cool "$COOL"
cat "$D/dump" > "$OUT/dump-end.txt"
echo "saved to $OUT"
