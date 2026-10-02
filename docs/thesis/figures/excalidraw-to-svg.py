#!/usr/bin/env python3
"""
Експорт .excalidraw -> SVG (попередній перегляд).

Підтримує підмножину, яке генерує make-mutation-diagram.py: прямокутники,
текст і стрілки. Не є повноцінним рендерером Excalidraw -- призначено для
швидкої перевірки геометрії та для вставлення схем у роботу, коли потрібен
векторний рисунок.

Запуск:
    python3 docs/thesis/figures/excalidraw-to-svg.py <in.excalidraw> <out.svg>
"""

import json
import sys
import xml.sax.saxutils as su

FONT_STACK = "'Excalifont','Comic Sans MS','Segoe Print',cursive"


def esc(s):
    return su.escape(s or "")


def render(doc):
    els = doc["elements"]
    pad = 40
    xs = [e["x"] for e in els] + [e["x"] + e["width"] for e in els]
    ys = [e["y"] for e in els] + [e["y"] + e["height"] for e in els]
    x0, y0 = min(xs) - pad, min(ys) - pad
    w, h = max(xs) - x0 + pad, max(ys) - y0 + pad

    out = [
        f'<svg xmlns="http://www.w3.org/2000/svg" width="{w:.0f}" height="{h:.0f}" '
        f'viewBox="{x0:.0f} {y0:.0f} {w:.0f} {h:.0f}">',
        f'<rect x="{x0:.0f}" y="{y0:.0f}" width="{w:.0f}" height="{h:.0f}" fill="#ffffff"/>',
    ]

    for e in els:
        t = e["type"]
        x, y = e["x"], e["y"]
        stroke = e.get("strokeColor", "#1e1e1e")
        bg = e.get("backgroundColor", "transparent")

        if t == "rectangle":
            r = 12 if e.get("roundness") else 0
            fill = "none" if bg == "transparent" else bg
            out.append(
                f'<rect x="{x:.1f}" y="{y:.1f}" width="{e["width"]:.1f}" '
                f'height="{e["height"]:.1f}" rx="{r}" ry="{r}" fill="{fill}" '
                f'stroke="{stroke}" stroke-width="{e.get("strokeWidth",2)}"/>'
            )

        elif t == "text":
            size = e.get("fontSize", 20)
            align = e.get("textAlign", "center")
            # наближене вирівнювання: Excalidraw робить це внутрішньо
            anchor = {"center": "middle", "left": "start", "right": "end"}[align]
            tx = x + e["width"] / 2 if align == "center" else x
            for i, line in enumerate((e.get("text") or "").split("\n")):
                ty = y + size + i * size * 1.25
                out.append(
                    f'<text x="{tx:.1f}" y="{ty:.1f}" font-size="{size}" '
                    f'font-family="{FONT_STACK}" fill="{e.get("strokeColor","#1e1e1e")}" '
                    f'text-anchor="{anchor}">{esc(line)}</text>'
                )

        elif t == "arrow":
            pts = e.get("points") or [[0, 0], [e["width"], e["height"]]]
            (x1, y1), (x2, y2) = pts[0], pts[1]
            ax, ay = x + x1, y + y1
            bx, by = x + x2, y + y2
            out.append(
                f'<line x1="{ax:.1f}" y1="{ay:.1f}" x2="{bx:.1f}" y2="{by:.1f}" '
                f'stroke="{stroke}" stroke-width="{e.get("strokeWidth",2)}" '
                f'marker-end="url(#ah)"/>'
            )

    out.append(
        '<defs><marker id="ah" markerWidth="10" markerHeight="8" refX="9" refY="4" '
        'orient="auto"><path d="M0,0 L10,4 L0,8 z" fill="#1e1e1e"/></marker></defs>'
    )
    out.append("</svg>")
    return "\n".join(out)


if __name__ == "__main__":
    src, dst = sys.argv[1], sys.argv[2]
    with open(src, encoding="utf-8") as fh:
        doc = json.load(fh)
    with open(dst, "w", encoding="utf-8") as fh:
        fh.write(render(doc))
    print(f"{src} -> {dst}")
