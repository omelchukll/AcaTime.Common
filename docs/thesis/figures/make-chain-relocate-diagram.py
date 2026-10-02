#!/usr/bin/env python3
"""
Генератор схеми операції chain-relocate — рис. 2.5.

Джерела в доповіді немає, схему намальовано заново за текстом розділу 2.5
і за кодом `Individual.TryChainRelocate` / `TryChainRelocateRandom`
(Acatime.Algorithm.Genetic/Models/Genetic/Individual.cs:1597).

Зміст схеми — два кроки витіснення:
  1) серія A переноситься на випадковий валідний домен, її два домени
     звільняються (пунктир);
  2) серія B, що має спільного викладача або спільну групу з A, переноситься
     саме у звільнений домен — не у випадковий. Саме тому другий крок
     припустимий за жорсткими умовами.

Кольори, шрифт і roughness беруться зі спільного STYLE (див. excalidraw_base.py).
Каркас такий самий, як у двох інших нових схемах: панель + сітка доменів
зліва, пояснення праворуч.

Запуск:
    python3 docs/thesis/figures/make-chain-relocate-diagram.py

Результат:
    docs/thesis/figures/chain-relocate.excalidraw
"""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import excalidraw_base as base
from excalidraw_base import STYLE, DomainGrid, arrow, rect, text

# --- геометрія (усі координати кратні 10) --------------------------------

COLS, ROWS = 4, 3                 # 4 дати × 3 пари
CELL_W, CELL_H, GAP = 110, 60, 10
HEADER_H, ROW_HEADER_W = 30, 70

PAD_X, PAD_TOP, CAPTION_GAP = 20, 20, 10

GRID_W = ROW_HEADER_W + COLS * CELL_W + (COLS - 1) * GAP        # 540
GRID_H = HEADER_H + ROWS * CELL_H + (ROWS - 1) * GAP             # 230
PANEL_X = 60
COL_X = PANEL_X + PAD_X                                          # 80
PANEL_W = GRID_W + 2 * PAD_X                                     # 580
PANEL_H = 310                                                     # кратно 10
CENTER_X = PANEL_X + PANEL_W // 2                                # 350
TXT_X, TXT_W = 700, 560
CANVAS_W = 1320

TITLE_Y, SUB_Y, PANEL_STEP = 30, 80, 40
P1_Y = 130
P2_Y = P1_Y + PANEL_H + PANEL_STEP                               # 480
P3_Y = P2_Y + PANEL_H + PANEL_STEP                               # 830
LEGEND_Y = P3_Y + PANEL_H + 40                                    # 1180
NOTE_Y = LEGEND_Y + 50                                           # 1230

# --- наповнення сіток доменів ---------------------------------------------
# A — дві комірки пари 2 у датах 2-3; B — пара 1, дати 3-4; C — не зачіпається

A_OLD = [(1, 1), (1, 2)]
B_OLD = [(0, 2), (0, 3)]
C_OLD = [(2, 0), (2, 1)]
A_NEW = [(2, 2), (2, 3)]
B_NEW = A_OLD            # сюди B і переноситься: у домен, який звільнила A


def spans(occupied):
    """Заповнює всі інші комірки вільними доменами (сірий)."""
    filled = {cell: "free" for r in range(ROWS) for c in range(COLS)
              if (cell := (r, c)) not in occupied}
    filled.update(occupied)
    return filled


def letters(pairs):
    """{комірка: літера серії} з переліку пар ((row, col), "A")."""
    return {cell: name for cell, name in pairs}


LABELS_1 = letters([(c, "A") for c in A_OLD] + [(c, "B") for c in B_OLD] +
                   [(c, "C") for c in C_OLD])
LABELS_2 = letters([(c, "A") for c in A_NEW] + [(c, "B") for c in B_OLD] +
                   [(c, "C") for c in C_OLD])
LABELS_3 = letters([(c, "B") for c in B_NEW] + [(c, "C") for c in C_OLD] +
                   [(c, "A") for c in A_NEW])

SPANS_1 = spans(dict(
    [(c, "healthy") for c in A_OLD + B_OLD + C_OLD]))

# крок 1: A на новому місці, її домени звільнені (пунктир)
SPANS_2 = spans(dict(
    [(c, "healthy") for c in B_OLD + C_OLD] +
    [(c, "changed") for c in A_NEW] +
    [(c, "vacant") for c in A_OLD]))

# крок 2: B точно на місці A, власні домени B звільнені
SPANS_3 = spans(dict(
    [(c, "healthy") for c in C_OLD] +
    [(c, "changed") for c in A_NEW + B_NEW] +
    [(c, "vacant") for c in B_OLD]))

STAGES = [
    # (y панелі, заповнення, написи в комірках, підпис під сіткою, пояснення)
    (P1_Y, SPANS_1, LABELS_1, "Хромосома до операції",
     "1. Початковий стан\n"
     "Серія A обрана випадково зі списку серій.\n"
     "Серія B — кандидат на друге перенесення: вона\n"
     "має спільного викладача або спільну групу з A.\n"
     "Решта комірок належать іншим серіям і не зачіпаються."),
    (P2_Y, SPANS_2, LABELS_2, "Після кроку 1: A на новому місці",
     "2. Крок 1: A на випадковий валідний домен\n"
     "Домен обирається довільно серед вільних, які\n"
     "проходять перевірку жорстких умов. Два домени,\n"
     "які займала A, звільняються — вони позначені пунктиром."),
    (P3_Y, SPANS_3, LABELS_3, "Після кроку 2: B зайняла місце A",
     "3. Крок 2: B саме у звільнений домен\n"
     "B переноситься не у випадковий домен, а туди, де\n"
     "звільнила A. Місце гарантовано вільне, тому другий\n"
     "крок припустимий за жорсткими умовами майже завжди."),
]

LEGEND = [
    (STYLE["green_bg"], "початкове розміщення\nсерії", False),
    (STYLE["red_bg"], "нове розміщення\nпісля кроку", False),
    ("transparent", "вільний домен", False),
    ("transparent", "звільнений домен\n(пунктир)", True),
]


def panel(y, spans_map, labels, caption, explanation):
    """Панель однієї стадії: рамка, сітка доменів, підпис, пояснення праворуч."""
    els = [rect(PANEL_X, y, PANEL_W, PANEL_H, "transparent", stroke_width=1)]

    grid = DomainGrid(COL_X, y + PAD_TOP, COLS, ROWS, CELL_W, CELL_H, GAP,
                      HEADER_H, ROW_HEADER_W)
    els += grid.headers()
    els += grid.cells(spans_map, labels=labels)

    els.append(text(COL_X, y + PAD_TOP + GRID_H + CAPTION_GAP, GRID_W, caption,
                    size=17, align="center"))

    th = int(17 * 1.25) * (explanation.count("\n") + 1)
    els.append(text(TXT_X, y + (PANEL_H - th) // 2, TXT_W, explanation, size=17))
    return els


def build():
    base.reset_seeds()          # щоб перегенерування не бруднило diff
    els = [
        text(PANEL_X, TITLE_Y, CANVAS_W - PANEL_X,
             "Операція chain-relocate: витіснення двох серій", size=26),
        text(PANEL_X, SUB_Y, CANVAS_W - PANEL_X,
             "Крок 1 — серія A на випадковий валідний домен. "
             "Крок 2 — серія B у домен, який звільнила A.", size=17),
    ]

    for y, spans_map, labels, caption, explanation in STAGES:
        els += panel(y, spans_map, labels, caption, explanation)

    # стрілки між панелями: кінці впираються в рамки панелей
    for i, (y, *_rest) in enumerate(STAGES[:2]):
        bottom = y + PANEL_H
        els.append(arrow(CENTER_X, bottom, CENTER_X, bottom + PANEL_STEP))
        els.append(text(CENTER_X + 30, bottom + PANEL_STEP // 2 - 11, 300,
                        f"крок {i + 1}", size=15))

    # умовні позначення
    els += base.legend(PANEL_X, LEGEND_Y, CANVAS_W - PANEL_X, LEGEND)

    els.append(text(PANEL_X, NOTE_Y, CANVAS_W - PANEL_X,
                    "Операція виконується на клоні: дві незалежні спроби, бюджет часу — 600 мс.\n"
                    "Приймається лише повний розклад із вищою оцінкою. Напрямний варіант (перебір серій\n"
                    "із найкращим підсумком) відхилено: суцільний перебір пошкоджував стан движка оцінювання.",
                    size=15))

    return base.new_doc(els)


if __name__ == "__main__":
    doc = build()
    path = base.save(doc, "chain-relocate.excalidraw")
    print(f"записано {path} ({len(doc['elements'])} елементів)\nперевірка:")
    base.validate(doc)