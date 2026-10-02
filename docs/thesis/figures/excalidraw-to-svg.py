#!/usr/bin/env python3
"""
Експорт .excalidraw -> SVG (попередній перегляд і вставка в роботу).

Підтримує підмножину, яке генерує excalidraw_base.py: прямокутники,
еліпси, ромби, текст і стрілки (в тому числі ламані), пунктирні контури.
Не є повноцінним рендерером Excalidraw -- призначено для швидкої перевірки
геометрії та для вставлення схем у роботу, коли потрібен векторний рисунок.

Запуск:
    python3 docs/thesis/figures/excalidraw-to-svg.py <in.excalidraw> <out.svg>
"""

import json
import sys
import xml.sax.saxutils as su

FONT_STACK = "'Excalifont','Comic Sans MS','Segoe Print',cursive"
DASH = ' stroke-dasharray="8 6"'


def esc(s):
    return su.escape(s or "")


def _stroke(e):
    """Атрибути обведення: пунктир, колір, товщина."""
    style = e.get("strokeStyle") == "dashed"
    return (f' stroke="{e.get("strokeColor", "#1e1e1e")}" '
            f'stroke-width="{e.get("strokeWidth", 2)}"'
            + (DASH if style else ""))


def _fill(e):
    bg = e.get("backgroundColor", "transparent")
    return "none" if bg == "transparent" else bg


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
        fill, stroke = _fill(e), _stroke(e)

        if t == "rectangle":
            r = 12 if e.get("roundness") else 0
            out.append(
                f'<rect x="{x:.1f}" y="{y:.1f}" width="{e["width"]:.1f}" '
                f'height="{e["height"]:.1f}" rx="{r}" ry="{r}" fill="{fill}"'
                f'{stroke}/>'
            )

        elif t == "ellipse":
            cx, cy = x + e["width"] / 2, y + e["height"] / 2
            out.append(
                f'<ellipse cx="{cx:.1f}" cy="{cy:.1f}" rx="{e["width"] / 2:.1f}" '
                f'ry="{e["height"] / 2:.1f}" fill="{fill}"{stroke}/>'
            )

        elif t == "diamond":
            pts = e.get("points") or [[0, e["height"] / 2], [e["width"] / 2, 0],
                                      [e["width"], e["height"] / 2],
                                      [e["width"] / 2, e["height"]]]
            poly = " ".join(f"{x + px:.1f},{y + py:.1f}" for px, py in pts)
            out.append(f'<polygon points="{poly}" fill="{fill}"{stroke}/>')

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
            abs_pts = [(x + px, y + py) for px, py in pts]
            path = " ".join(f"{'M' if i == 0 else 'L'}{px:.1f},{py:.1f}"
                            for i, (px, py) in enumerate(abs_pts))
            markers = ""
            if e.get("startArrowhead"):
                markers += ' marker-start="url(#ah)"'
            if e.get("endArrowhead"):
                markers += ' marker-end="url(#ah)"'
            out.append(f'<path d="{path}" fill="none"{stroke}{markers}/>')

    out.append(
        '<defs><marker id="ah" markerWidth="10" markerHeight="8" refX="9" refY="4" '
        'orient="auto-start-reverse"><path d="M0,0 L10,4 L0,8 z" fill="#1e1e1e"/>'
        '</marker></defs>'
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
