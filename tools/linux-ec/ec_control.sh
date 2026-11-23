#!/bin/sh
# Fan-table experiment: steady CPU load, switch through the HP firmware fan tables with the BIOS's own mailbox
# sequence, log fan RPM + EC memory + temperatures once per second.
# Needs: sudo insmod hp_ec_ffa.ko allow_write=1
# usage: sudo ./ec_control.sh [OUTDIR] [SECONDS_PER_MODE]
set -eu
OUT=${1:-./ec-control-$(date +%Y%m%d-%H%M%S)}
PER=${2:-75}
CODES="5 1 0 4 2 3"          # Adaptive, Performance, Balanced, (unlabeled 4), Cool, Quiet
FINAL=1                      # leave the EC on Performance (SparkHelper re-applies your profile in Windows anyway)
LIMIT=95000                  # thermal guard, millidegrees C (any thermal zone)
D=/sys/kernel/debug/hp_ec
[ -w "$D/fanmode" ] || { echo "load the module with writes enabled: sudo insmod hp_ec_ffa.ko allow_write=1"; exit 1; }
mkdir -p "$OUT"
uname -a > "$OUT/system.txt"
cat /sys/module/hp_ec_ffa/parameters/ranges > "$OUT/ranges.txt"
for z in /sys/class/thermal/thermal_zone*; do echo "$(basename "$z") $(cat "$z/type")"; done > "$OUT/thermal-zones.txt"
echo "phase,epoch,rpm,ec_hex,temps_mC" > "$OUT/ec.csv"

PIDS=""
start_load() { n=$(nproc); while [ "$n" -gt 0 ]; do sh -c 'while :; do :; done' & PIDS="$PIDS $!"; n=$((n - 1)); done; }
stop_load() { [ -n "$PIDS" ] && kill $PIDS 2>/dev/null || true; PIDS=""; }
guarded=0
cleanup() { stop_load; echo "$FINAL" > "$D/fanmode" 2>/dev/null || true; }
trap cleanup EXIT INT TERM

sample() {
	t=$(cat /sys/class/thermal/thermal_zone*/temp 2>/dev/null | tr '\n' ' ')
	printf '%s,%s,%s,%s\n' "$1" "$(date +%s.%N)" "$(cat "$D/csv")" "$t" >> "$OUT/ec.csv"
	max=0; for v in $t; do [ "$v" -gt "$max" ] 2>/dev/null && max=$v; done
	if [ "$max" -ge "$LIMIT" ] && [ "$guarded" -eq 0 ]; then
		guarded=1; stop_load; echo 1 > "$D/fanmode"
		echo "THERMAL GUARD: $max mC >= $LIMIT; load stopped, fan table -> Performance" | tee -a "$OUT/guard.txt"
	fi
}
run() { i=0; while [ "$i" -lt "$2" ]; do sample "$1"; sleep 1; i=$((i + 1)); done; echo "$1: rpm $(cat "$D/rpm")"; }

cat "$D/dump" > "$OUT/dump-start.txt"
run baseline 20
start_load
for c in $CODES; do
	[ "$guarded" -eq 1 ] && break
	if echo "$c" > "$D/fanmode"; then echo "fan table -> HP code $c"; else echo "fan table $c: mailbox busy, retrying"; sleep 1; echo "$c" > "$D/fanmode"; fi
	cat "$D/dump" > "$OUT/dump-mode$c-start.txt"
	run "mode$c" "$PER"
	cat "$D/dump" > "$OUT/dump-mode$c-end.txt"
done
stop_load
echo "$FINAL" > "$D/fanmode"
run cool 90
dmesg | grep hp_ec_ffa > "$OUT/dmesg-hp_ec.txt" || true
echo "saved to $OUT"
