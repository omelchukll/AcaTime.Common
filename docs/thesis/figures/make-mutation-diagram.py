#!/usr/bin/env python3
"""
Генератор .excalidraw для рисунків дисертації.

Формат .excalidraw — це звичайний JSON, тому схеми можна тримати в git,
диффати, редагувати кодом і відкривати в застосунку Excalidraw для ручних
правок. Окремий MCP не потрібен.

Запуск:
    python3 docs/thesis/figures/make-mutation-diagram.py

Результат:
    docs/thesis/figures/mutation.excalidraw

Правила, щоб усі схеми виглядали однаково:
  * один стиль кольорів, визначений у STYLE нижче;
  * roughness=1 — «живі» лінії Excalidraw, як у решті схем;
  * шрифт Excalifont (fontFamily 5), як у презентації;
  * координати кратні 10, щоб сітка читалася оком.
"""

import json
import random
import uuid

# --- Стиль ---------------------------------------------------------------

STYLE = {
    "green_bg": "#b2f2bb",   # здоровий стан
    "red_bg": "#ffc9c9",     # застосована мутація
    "blue_bg": "#a5d8ff",    # пересаджені гени (використовується в схемі HGT)
    "stroke": "#1e1e1e",
    "text": "#1e1e1e",
    "font": 5,               # Excalifont
    "roughness": 1,
}

CELL_W, CELL_H, CELL_GAP = 130, 74, 20
COL_X = {"donor": 210, "offspring": 640}
TOP_Y = 150
FITNESS_Y = 100


def _seed():
    return random.randint(1, 2 ** 31 - 1)


def _base(el_type, x, y, w, h, stroke=None, bg="transparent"):
    """Спільні поля елемента Excalidraw. Повний набір потрібен, щоб файл
    відкрився в застосунку, а не лише в бібліотеці."""
    return {
        "id": uuid.uuid4().hex[:16],
        "type": el_type,
        "x": x, "y": y, "width": w, "height": h,
        "angle": 0,
        "strokeColor": stroke or STYLE["stroke"],
        "backgroundColor": bg,
        "fillStyle": "solid",
        "strokeWidth": 2,
        "strokeStyle": "solid",
        "roughness": STYLE["roughness"],
        "opacity": 100,
        "groupIds": [],
        "frameId": None,
        "roundness": {"type": 3} if el_type == "rectangle" else None,
        "seed": _seed(),
        "version": 1,
        "versionNonce": _seed(),
        "isDeleted": False,
        "boundElements": None,
        "updated": 1,
        "link": None,
        "locked": False,
    }


def rect(x, y, w, h, bg):
    return _base("rectangle", x, y, w, h, bg=bg)


def text(x, y, w, content, size=20, align="center"):
    lines = content.split("\n")
    lh = int(size * 1.25)
    el = _base("text", x, y, w, lh * len(lines))
    el.update({
        "fontSize": size,
        "fontFamily": STYLE["font"],
        "text": content,
        "originalText": content,
        "textAlign": align,
        "verticalAlign": "top",
        "containerId": None,
        "autoResize": True,
        "lineHeight": 1.25,
    })
    return el


def arrow(x1, y1, x2, y2):
    el = _base("arrow", x1, y1, x2 - x1, y2 - y1)
    el.update({
        "points": [[0, 0], [x2 - x1, y2 - y1]],
        "lastCommittedPoint": None,
        "startBinding": None,
        "endBinding": None,
        "startArrowhead": None,
        "endArrowhead": "arrow",
        "elbowed": False,
    })
    return el


# --- Схема ---------------------------------------------------------------

def build():
    els = []
    n = 6

    els.append(text(180, 30, 620, "Локальний пошук. Мутація", size=28))

    # ліва колонка — стан до мутації, усі комірки здорові
    for i in range(n):
        els.append(rect(COL_X["donor"], TOP_Y + i * (CELL_H + CELL_GAP),
                        CELL_W, CELL_H, STYLE["green_bg"]))
    els.append(text(COL_X["donor"], FITNESS_Y, CELL_W, "10", size=26))
    els.append(text(COL_X["donor"] - 40, TOP_Y + n * (CELL_H + CELL_GAP) + 10,
                    CELL_W + 80, "Хромосома до мутації", size=20))

    # права колонка — стан після мутації, четверта комірка змінена
    for i in range(n):
        bg = STYLE["red_bg"] if i == 3 else STYLE["green_bg"]
        els.append(rect(COL_X["offspring"], TOP_Y + i * (CELL_H + CELL_GAP),
                        CELL_W, CELL_H, bg))
    els.append(text(COL_X["offspring"], FITNESS_Y, CELL_W, "14", size=26))
    els.append(text(COL_X["offspring"] - 40, TOP_Y + n * (CELL_H + CELL_GAP) + 10,
                    CELL_W + 80, "Хромосома після мутації", size=20))

    # стрілка операції
    mid = TOP_Y + 2 * (CELL_H + CELL_GAP) + CELL_H // 2
    els.append(arrow(COL_X["donor"] + CELL_W + 30, mid,
                     COL_X["offspring"] - 30, mid))
    els.append(text(COL_X["donor"] + CELL_W, mid - 60,
                    COL_X["offspring"] - COL_X["donor"] - CELL_W,
                    "Пошук позитивної мутації", size=20))

    doc = {
        "type": "excalidraw",
        "version": 2,
        "source": "https://excalidraw.com",
        "elements": els,
        "appState": {"gridSize": None, "viewBackgroundColor": "#ffffff"},
        "files": {},
    }
    return doc


if __name__ == "__main__":
    import os
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                       "mutation.excalidraw")
    doc = build()
    with open(out, "w", encoding="utf-8") as fh:
        json.dump(doc, fh, ensure_ascii=False, indent=2)
    print(f"записано {out} ({len(doc['elements'])} елементів)")
