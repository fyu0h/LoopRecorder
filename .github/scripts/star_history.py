"""Keep aggregate Star observations and render the README images without a chart service."""

import csv
import math
import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path

DOCS = Path(__file__).resolve().parents[2] / "docs"
LOCAL = timezone(timedelta(hours=8))
FONT = "Segoe UI,Helvetica,Arial,sans-serif"
STAR = "M10 0l3 6.2 6.8 1-4.9 4.8 1.2 6.8L10 15.5l-6.1 3.3L5.1 12 .2 7.2l6.8-1Z"


def badge(count):
    width = 86 + len(f"{count:,}") * 8
    return f"""<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="24" role="img">
  <title>GitHub Stars · {count:,}</title>
  <rect width="{width}" height="24" rx="6" fill="#162947"/>
  <path transform="translate(8 5) scale(.7)" d="{STAR}" fill="#ffcc5a"/>
  <g font-family="{FONT}" font-size="12" fill="#fff">
    <text x="28" y="16">Stars</text>
    <path d="M65 5V19" stroke="#53698a"/>
    <text x="{(width+65)/2}" y="16" text-anchor="middle" font-weight="600">{count:,}</text>
  </g>
</svg>
"""


def chart(points):
    first, last = points[0][0], points[-1][0]
    count = points[-1][1]
    peak = max(n for _, n in points)
    unit = 10 ** max(0, len(str(peak)) - 2)
    step = max(1, math.ceil(peak / (3 * unit))) * unit
    span = (last - first).total_seconds()

    def x(t):
        return round(248 + 590 * (t - first).total_seconds() / span, 2) if span else 543

    def y(n):
        return round(140 - 36 * n / step, 2)

    parts = [f"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 888 190" width="888" height="190" role="img">
  <title>GitHub Star History · {count:,} Stars</title>
  <desc>自 {first:%Y-%m-%d} 起记录，最近一次记录为 {last:%Y-%m-%d %H:%M} (UTC+8)。</desc>
  <rect width="888" height="190" rx="15" fill="#142743"/>
  <g font-family="{FONT}" font-size="13" fill="#b1c4df">
    <path transform="translate(28 31)" d="{STAR}" fill="#ffcc5a"/>
    <text x="56" y="47" font-size="17" font-weight="600" fill="#fff">GitHub Stars</text>
    <text x="27" y="110" font-size="40" font-weight="600" fill="#fff">{count:,}</text>
    <text x="29" y="151">始于 {first:%Y-%m-%d}</text>
    <path d="M202 24V166" stroke="#354b6b"/>"""]
    for tick in range(4):
        level = tick * step
        parts.append(f'    <path d="M248 {y(level)}h590" stroke="#314968" stroke-dasharray="4 4"/>')
        parts.append(f'    <text x="240" y="{y(level)+4}" text-anchor="end">{level}</text>')

    if span:
        path = f"M248 {y(points[0][1])}"
        for t, n in points[1:]:
            path += f"H{x(t)}V{y(n)}"
        parts.append(f'    <path d="{path}V140H248Z" fill="#4acdb9" opacity=".12"/>')
        parts.append(f'    <path d="{path}" fill="none" stroke="#61e1cc" stroke-width="3" stroke-linejoin="round"/>')
        fmt = "%H:%M:%S" if span < 60 else "%H:%M" if first.date() == last.date() else "%Y-%m-%d"
        parts.append(f'    <text x="248" y="167">{first:{fmt}}</text>')
        parts.append(f'    <text x="838" y="167" text-anchor="end">{last:{fmt}}</text>')
    else:
        parts.append(f'    <text x="543" y="167" text-anchor="middle">{first:%Y-%m-%d}</text>')
        parts.append('    <text x="543" y="86" fill="#c7d9f3" text-anchor="middle" font-size="15">首次记录</text>')

    parts.append(f'    <circle cx="{x(last)}" cy="{y(count)}" r="10" fill="#61e1cc" opacity=".18"/>')
    parts.append(f'    <circle cx="{x(last)}" cy="{y(count)}" r="5" fill="#61e1cc"/>')
    return "\n".join(parts) + "\n  </g>\n</svg>\n"


def update(count, now, docs=DOCS):
    if count < 0:
        raise ValueError("Negative star count")
    history = docs / "star-history.csv"
    points = []
    if history.exists():
        with history.open(encoding="utf-8", newline="") as source:
            points = [(datetime.fromisoformat(row["time"]), int(row["stars"])) for row in csv.DictReader(source)]
    if not points or points[-1][1] != count:
        points.append((now.astimezone(LOCAL).replace(microsecond=0), count))
        with history.open("w", encoding="utf-8", newline="") as output:
            rows = csv.writer(output, lineterminator="\n")
            rows.writerow(["time", "stars"])
            rows.writerows((t.isoformat(), n) for t, n in points)
    images = docs / "images"
    (images / "stars.svg").write_text(badge(count), encoding="utf-8", newline="\n")
    (images / "star-history.svg").write_text(chart(points), encoding="utf-8", newline="\n")


if __name__ == "__main__":
    update(int(sys.argv[1]), datetime.now(LOCAL))
