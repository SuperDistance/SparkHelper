"""Draws the profile charts in the README from the measurements in docs/RESEARCH.md.

    python tools/readme_charts.py

Writes docs/images/chart-<name>-light.svg and -dark.svg. The numbers are the battery run of 2026-12-13 on the
HP OmniBook X 14-ks ("Profiles on battery" in docs/RESEARCH.md); change them here when that table changes.
"""
from pathlib import Path

PROFILES = ["Performance", "Efficient", "Battery Saver"]

# Measured values, in profile order.
CPU_ALL = [624, 636, 352]            # M iterations/s, `spark load cpu`
CPU_ONE = [0.637, 0.668, 1.620]      # s for the single-threaded loop
GPU = [66.2, 69.1, 41.5]             # G iterations/s, `spark load gpu`
LLM_READ = [1812, 1921, 1359]        # tokens/s, prompt read
LLM_WRITE = [111.8, 113.5, 76.1]     # tokens/s, generation
W_LIGHT = [30.9, 16.2, 10.1]         # system W, no load test running (one core busy in the background)
W_CPU = [40.4, 39.4, 16.7]
W_GPU = [36.0, 35.8, 22.8]
W_BOTH = [47.9, 48.5, 31.4]
W_LLM = [64.3, 64.2, 45.7]           # system W during LLM generation, from the 2 s telemetry log
BATTERY_WH = 79.6

THEMES = {
    "light": dict(surface="#ffffff", ink="#191919", ink2="#666666", grid="#e7e7e7", base="#c2c2c2", series=["#f47230", "#00b894", "#257de0"]),
    "dark": dict(surface="#0d1117", ink="#efefef", ink2="#9c9c9c", grid="#303030", base="#474747", series=["#e76624", "#00a888", "#338ced"]),
}
FONT = "system-ui,-apple-system,'Segoe UI',sans-serif"
WIDTH, X0, PLOT = 760, 196, 430      # image width, bar baseline, pixels for the axis domain
BAR, GAP, GROUP_GAP = 12, 2, 18


def relative(values, invert=False):
    base = values[0]
    return [base / v * 100 if invert else v / base * 100 for v in values]


def bar(x, y, w, h, fill):
    """A bar that is square at the baseline and rounded at the data end."""
    r = min(4, w / 2, h / 2)
    return (f'<path d="M{x},{y}h{w - r:.1f}a{r},{r} 0 0 1 {r},{r}v{h - 2 * r}a{r},{r} 0 0 1 -{r},{r}h-{w - r:.1f}z" '
            f'fill="{fill}"/>')


def chart(title, subtitle, groups, domain, ticks, tick_text, note, theme):
    t = THEMES[theme]
    group_h = 3 * BAR + 2 * GAP
    top = 92
    plot_h = len(groups) * group_h + (len(groups) - 1) * GROUP_GAP
    height = top + plot_h + 64
    scale = PLOT / domain
    out = [f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {WIDTH} {height}" width="{WIDTH}" height="{height}" '
           f'font-family="{FONT}" role="img" aria-label="{title}">',
           f'<text x="0" y="20" font-size="16" font-weight="600" fill="{t["ink"]}">{title}</text>',
           f'<text x="0" y="40" font-size="12" fill="{t["ink2"]}">{subtitle}</text>']
    x = 0
    for name, colour in zip(PROFILES, t["series"]):
        out.append(f'<rect x="{x}" y="57" width="10" height="10" rx="2" fill="{colour}"/>')
        out.append(f'<text x="{x + 16}" y="66" font-size="12" fill="{t["ink2"]}">{name}</text>')
        x += 16 + 7 * len(name) + 22
    for tick in ticks:
        gx = X0 + tick * scale
        colour = t["base"] if tick == 0 else t["grid"]
        out.append(f'<line x1="{gx:.1f}" y1="{top - 8}" x2="{gx:.1f}" y2="{top + plot_h + 8}" stroke="{colour}" stroke-width="1"/>')
        out.append(f'<text x="{gx:.1f}" y="{top + plot_h + 24}" font-size="11" text-anchor="middle" fill="{t["ink2"]}">{tick_text(tick)}</text>')
    y = top
    for label, sub, values, texts in groups:
        mid = y + group_h / 2
        if sub:
            out.append(f'<text x="0" y="{mid - 2:.1f}" font-size="13" fill="{t["ink"]}">{label}</text>')
            out.append(f'<text x="0" y="{mid + 13:.1f}" font-size="11" fill="{t["ink2"]}">{sub}</text>')
        else:
            out.append(f'<text x="0" y="{mid + 4.5:.1f}" font-size="13" fill="{t["ink"]}">{label}</text>')
        for i, (value, text) in enumerate(zip(values, texts)):
            by = y + i * (BAR + GAP)
            w = max(value * scale, 2)
            out.append(bar(X0, by, round(w, 1), BAR, t["series"][i]))
            out.append(f'<text x="{X0 + w + 6:.1f}" y="{by + BAR - 2}" font-size="11.5" fill="{t["ink"]}" '
                       f'stroke="{t["surface"]}" stroke-width="3" paint-order="stroke">{text}</text>')
        y += group_h + GROUP_GAP
    out.append(f'<text x="0" y="{height - 8}" font-size="11" fill="{t["ink2"]}">{note}</text>')
    out.append("</svg>")
    return "\n".join(out) + "\n"


def num(v):
    return f"{v:,.0f}"


NOTE = "HP OmniBook X 14-ks on battery, BIOS F.06, one run per profile (2026-12-13): single numbers are about ±10 %."

CHARTS = {
    "speed": dict(
        title="Speed by profile, on battery",
        subtitle="Bar length is speed relative to Performance. The number at the bar is the measured value.",
        groups=[
            ("All CPU cores", "M iterations/s", relative(CPU_ALL), [num(v) for v in CPU_ALL]),
            ("One CPU core", "relative speed", relative(CPU_ONE, invert=True), [f"{v:.0f} %" for v in relative(CPU_ONE, invert=True)]),
            ("GPU compute", "G iterations/s", relative(GPU), [f"{v:.0f}" for v in GPU]),
            ("LLM prompt read", "tokens/s", relative(LLM_READ), [num(v) for v in LLM_READ]),
            ("LLM generation", "tokens/s", relative(LLM_WRITE), [num(v) for v in LLM_WRITE]),
        ],
        domain=125, ticks=[0, 25, 50, 75, 100], tick_text=lambda v: f"{v} %", note=NOTE),
    "draw": dict(
        title="System draw by profile, on battery",
        subtitle="Watts leaving the battery: processor, GPU, memory, screen and everything else.",
        groups=[
            ("Light use", "one core busy in the background", W_LIGHT, [f"{v:.0f} W" for v in W_LIGHT]),
            ("All CPU cores busy", "", W_CPU, [f"{v:.0f} W" for v in W_CPU]),
            ("GPU busy", "synthetic compute load", W_GPU, [f"{v:.0f} W" for v in W_GPU]),
            ("CPU and GPU busy", "synthetic compute load", W_BOTH, [f"{v:.0f} W" for v in W_BOTH]),
            ("LLM generation", "memory-bound GPU work", W_LLM, [f"{v:.0f} W" for v in W_LLM]),
        ],
        domain=74, ticks=[0, 10, 20, 30, 40, 50, 60], tick_text=lambda v: f"{v} W", note=NOTE),
    "efficiency": dict(
        title="What a charge buys, relative to Performance",
        subtitle="Runtime is the 79.6 Wh battery divided by the measured draw. Work per watt-hour is speed divided by draw.",
        groups=[
            ("Runtime in light use", "estimated hours", relative(W_LIGHT, invert=True), [f"{BATTERY_WH / w:.1f} h" for w in W_LIGHT]),
            ("CPU work per watt-hour", "all cores busy", relative([s / w for s, w in zip(CPU_ALL, W_CPU)]),
             [f"{v / 100:.2f}×" for v in relative([s / w for s, w in zip(CPU_ALL, W_CPU)])]),
            ("GPU work per watt-hour", "synthetic compute load", relative([s / w for s, w in zip(GPU, W_GPU)]),
             [f"{v / 100:.2f}×" for v in relative([s / w for s, w in zip(GPU, W_GPU)])]),
            ("LLM tokens per watt-hour", "generation", relative([s / w for s, w in zip(LLM_WRITE, W_LLM)]),
             [f"{v / 100:.2f}×" for v in relative([s / w for s, w in zip(LLM_WRITE, W_LLM)])]),
        ],
        domain=350, ticks=[0, 100, 200, 300], tick_text=lambda v: f"{v // 100}×", note=NOTE),
}

if __name__ == "__main__":
    images = Path(__file__).resolve().parent.parent / "docs" / "images"
    for name, spec in CHARTS.items():
        for theme in THEMES:
            (images / f"chart-{name}-{theme}.svg").write_text(chart(theme=theme, **spec), encoding="utf-8", newline="\n")
            print(f"chart-{name}-{theme}.svg")
