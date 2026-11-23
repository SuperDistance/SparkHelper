#!/usr/bin/env python3
"""Find EC registers that track fan speed or temperature in an ec_log.sh capture.

usage: python3 analyze.py <capture-dir>      (standard library only; runs on Linux or Windows)
"""
import csv
import math
import statistics
import sys
from pathlib import Path


def pearson(xs, ys):
    if len(xs) < 3:
        return 0.0
    mx, my = statistics.fmean(xs), statistics.fmean(ys)
    sx = math.sqrt(sum((x - mx) ** 2 for x in xs))
    sy = math.sqrt(sum((y - my) ** 2 for y in ys))
    return 0.0 if sx == 0 or sy == 0 else sum((x - mx) * (y - my) for x, y in zip(xs, ys)) / (sx * sy)


def main(run: Path):
    offsets = []
    for part in (run / "ranges.txt").read_text().strip().split(","):
        a, b = (int(v, 0) for v in part.split("-"))
        offsets.extend(range(a, b + 1))

    rows = list(csv.DictReader(open(run / "ec.csv", newline="")))
    rpm, tmax, phase, cols = [], [], [], {o: [] for o in offsets}
    for r in rows:
        hexs = r["ec_hex"]
        temps = [int(t) for t in r["temps_mC"].split() if t.lstrip("-").isdigit()]
        rpm.append(int(r["rpm"]))
        tmax.append(max(temps) / 1000 if temps else float("nan"))
        phase.append(r["phase"])
        for i, o in enumerate(offsets):
            h = hexs[2 * i:2 * i + 2]
            cols[o].append(int(h, 16) if h != "--" else None)

    print(f"{len(rows)} samples; fan RPM {min(rpm)}..{max(rpm)}; max zone temp {min(tmax):.1f}..{max(tmax):.1f} C")
    phases = list(dict.fromkeys(phase))
    for ph in phases:
        idx = [i for i, p in enumerate(phase) if p == ph]
        v, t = [rpm[i] for i in idx], [tmax[i] for i in idx]
        tail = idx[len(idx) // 2:]   # second half: closer to steady state
        print(f"  {ph:9} n={len(idx):3}  rpm avg {statistics.fmean(v):6.0f}  steady {statistics.fmean([rpm[i] for i in tail]):6.0f}"
              f"  max {max(v):5}  temp max {max(t):5.1f} C")

    # Bytes whose typical value differs between phases (e.g. per-fan-table constants written by the EC).
    if len(phases) > 2:
        print("\nBytes whose median differs between phases (fan-table parameters, limits, mode registers):")
        for o, v in cols.items():
            med = {}
            for ph in phases:
                vals = [x for x, p in zip(v, phase) if p == ph and x is not None]
                if vals:
                    med[ph] = int(statistics.median(vals))
            if len(set(med.values())) > 1:
                print(f"  0x{o:03x}  " + "  ".join(f"{ph}={val:#04x}" for ph, val in med.items()))

    changing = []
    for o, v in cols.items():
        vals = [x for x in v if x is not None]
        if len(set(vals)) > 1:
            idx = [i for i, x in enumerate(v) if x is not None]
            changing.append((o, min(vals), max(vals), len(set(vals)),
                             pearson([v[i] for i in idx], [rpm[i] for i in idx]),
                             pearson([v[i] for i in idx], [tmax[i] for i in idx])))
    print(f"\n{len(changing)} of {len(offsets)} bytes changed during the run")
    print("\nTop bytes by |correlation with fan RPM| (fan target / duty / level candidates):")
    print("  offset  min  max  distinct  r(rpm)  r(temp)")
    for o, lo, hi, n, rr, rt in sorted(changing, key=lambda c: -abs(c[4]))[:20]:
        print(f"  0x{o:03x}   {lo:3}  {hi:3}  {n:8}  {rr:+.2f}   {rt:+.2f}")
    print("\nTop bytes by |correlation with temperature| (sensor / thermal-limit candidates):")
    for o, lo, hi, n, rr, rt in sorted(changing, key=lambda c: -abs(c[5]))[:15]:
        print(f"  0x{o:03x}   {lo:3}  {hi:3}  {n:8}  {rr:+.2f}   {rt:+.2f}")

    print("\n16-bit big-endian words that track RPM (|r| > 0.9):")
    for o in offsets:
        if o + 1 not in cols:
            continue
        a, b = cols[o], cols[o + 1]
        idx = [i for i in range(len(rows)) if a[i] is not None and b[i] is not None]
        if len({a[i] for i in idx}) < 2 or len({b[i] for i in idx}) < 2:
            continue   # one byte constant: just the other byte, already listed above
        w = [(a[i] << 8) | b[i] for i in idx]
        if len(set(w)) > 2:
            r = pearson(w, [rpm[i] for i in idx])
            if abs(r) > 0.9:
                print(f"  0x{o:03x}-0x{o + 1:03x}  {min(w)}..{max(w)}  r={r:+.2f}")


if __name__ == "__main__":
    main(Path(sys.argv[1] if len(sys.argv) > 1 else "."))
