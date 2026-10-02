#!/usr/bin/env python3
"""
Генератор схеми розподілу операцій за циклом — рис. 2.8.

Джерела в доповіді немає, схему намальовано за текстом розділу 2.5 і за кодом
`GeneticScheduleAlgorithmUnit.GeneticAlgorithm` (:333-337) та `docs/thesis/plan.md`.

Ключове: операція вибирається НЕ випадково і не оцінюється щоразу, а береться
з фіксованого циклу довжиною в дев'ять кроків (`iteration % 9`) — при
`AdaptiveOperationPortfolio = false`, як у конфігурації, яка використовується.
Пропорція визначена порівнянням варіантів (bake-off), а не на оком.

Розподіл по слотах (GeneticScheduleAlgorithmUnit.cs:345-375):
    0, 6, 7 → chain-relocate          (3 кроки)
    1, 4    → мутація довгої серії     (2 кроки)
    2       → swap                     (1 крок)
    3       → мутація короткої серії   (1 крок)
    5       → destroy-repair           (1 крок)
    8       → hotspot-relocate         (1 крок)

Про кольори: шість операцій і чотири кольори палітри, тому кольором кодуємо не
операцію, а її РІД: «сліпа» (зелень), «з відкатом» (червоний), «цільова»
(сірий). Самі операції розрізняються підписами й таблицею внизу.

Запуск:
    python3 docs/thesis/figures/make-operation-cycle-diagram.py

Результат:
    docs/thesis/figures/operation-cycle.excalidraw
"""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import excalidraw_base as base
from excalidraw_base import STYLE, GREY, arrow, label, polyline, rect, text

# --- геометрія (усі координати кратні 10) --------------------------------

CANVAS_W = 1320
MARGIN = 60

SLOT_W, SLOT_H, SLOT_GAP = 120, 120, 10
SLOTS = 9
ROW_Y = 150
ROW_W = SLOTS * SLOT_W + (SLOTS - 1) * SLOT_GAP                # 1160

LOOP_Y = 310                                           # горизонталь циклу
TABLE_X, TABLE_Y, TABLE_W = MARGIN, 380, ROW_W
TABLE_H = 250
ROW_HEAD_Y = TABLE_Y + 46
ROW0 = TABLE_Y + 70
ROW_STEP = 30
CELL_W = 24

NOTE_Y = TABLE_Y + TABLE_H + 50
LEGEND_Y = NOTE_Y + 90

# слот -> (назва операції, колір категорії)
CYCLE = [
    (0, "chain-relocate", "blind"),
    (1, "довга серія", "blind"),
    (2, "swap", "blind"),
    (3, "коротка серія", "blind"),
    (4, "довга серія", "blind"),
    (5, "destroy-repair", "rollback"),
    (6, "chain-relocate", "blind"),
    (7, "chain-relocate", "blind"),
    (8, "hotspot-relocate", "targeted"),
]

FILL = {"blind": STYLE["green_bg"], "rollback": STYLE["red_bg"],
        "targeted": GREY}

TABLE = [
    ("chain-relocate", "слоти 0, 6, 7", "3 кроки", "blind"),
    ("мутація довгої серії", "слоти 1, 4", "2 кроки", "blind"),
    ("мутація короткої серії", "слот 3", "1 крок", "blind"),
    ("swap", "слот 2", "1 крок", "blind"),
    ("destroy-repair", "слот 5", "1 крок", "rollback"),
    ("hotspot-relocate", "слот 8", "1 крок", "targeted"),
]

COL_NAME, COL_SLOTS, COL_COUNT = TABLE_X + 50, TABLE_X + 500, TABLE_X + 760

LEGEND = [
    (STYLE["green_bg"], "«сліпа» операція:\nпокращення шукається\nмонотонно (7 кроків)", False),
    (STYLE["red_bg"], "операція з відкатом:\nможе прийняти гірший\nстан (destroy-repair)", False),
    (GREY, "цільова операція:\nвказує рушій оцінювання\n(hotspot-relocate)", False),
]


def slot_x(i):
    return MARGIN + i * (SLOT_W + SLOT_GAP)


def slot(i, name, kind):
    """Один крок циклу: номер зверху, назва операції під ним."""
    x = slot_x(i)
    els = [rect(x, ROW_Y, SLOT_W, SLOT_H, FILL[kind])]
    els.append(text(x, ROW_Y + 10, SLOT_W, str(i), size=16, align="center"))
    els.append(text(x + 5, ROW_Y + 44, SLOT_W - 10, name, size=12,
                    align="center"))
    return els


def table_row(y, name, slots, count, kind):
    return [
        rect(COL_NAME - 30, y, CELL_W, CELL_W, FILL[kind]),
        text(COL_NAME, y + 2, 440, name, size=16),
        text(COL_SLOTS, y + 2, 240, slots, size=16),
        text(COL_COUNT, y + 2, 160, count, size=16),
    ]


def build():
    base.reset_seeds()          # щоб перегенерування не бруднило diff
    els = [
        text(MARGIN, 30, CANVAS_W - 2 * MARGIN,
             "Розподіл операцій за циклом ітерації", size=26),
        text(MARGIN, 80, CANVAS_W - 2 * MARGIN,
             "Фіксований цикл довжиною в дев'ять кроків: номер операції — це "
             "iteration % 9, а вибір випадковий лише в межах самої операції.",
             size=17),
    ]

    # --- ряд із дев'яти кроків ---
    for i, name, kind in CYCLE:
        els += slot(i, name, kind)

    # --- стрілка циклу: з останнього слота в перший ---
    last = slot_x(SLOTS - 1) + SLOT_W
    first = slot_x(0) + SLOT_W // 2
    els.append(polyline([(last, ROW_Y + SLOT_H // 2), (last + 40, ROW_Y + SLOT_H // 2),
                         (last + 40, LOOP_Y), (first, LOOP_Y),
                         (first, ROW_Y + SLOT_H + 4)],
                        dashed=True, head="end"))
    els.append(text(MARGIN + 380, LOOP_Y + 10, 500,
                    "наступна ітерація: наступний слот циклу", size=15,
                    align="center"))

    # --- таблиця «операція → слоти → кількість кроків» ---
    els.append(rect(TABLE_X, TABLE_Y, TABLE_W, TABLE_H, "transparent",
                    stroke_width=1))
    els.append(text(TABLE_X + 20, TABLE_Y + 12, TABLE_W - 40,
                    "Операції і їхні слоти в циклі", size=17))
    for x, caption in ((COL_NAME, "Операція"), (COL_SLOTS, "Слоти"),
                       (COL_COUNT, "Кроків")):
        els.append(text(x, ROW_HEAD_Y, 240, caption, size=14))
    for i, (name, slots, count, kind) in enumerate(TABLE):
        els += table_row(ROW0 + i * ROW_STEP, name, slots, count, kind)

    # --- висновок: пропорція виміряна, а не вибрана на око ---
    els.append(text(MARGIN, NOTE_Y, CANVAS_W - 2 * MARGIN,
                    "Пропорція визначена порівнянням варіантів, а не на око: при чотирьох кроках на chain-relocate\n"
                    "середній приріст складав +17066 — це «голод» довгих серій, тоді як при трьох кроках він піднімався до +29108.\n"
                    "Тому цикл містить саме 3 кроки chain-relocate, 2 кроки мутації довгої серії та по одному кроку на решту операцій.",
                    size=16))

    els += base.legend(MARGIN, LEGEND_Y, CANVAS_W - 2 * MARGIN, LEGEND)
    return base.new_doc(els)


if __name__ == "__main__":
    doc = build()
    path = base.save(doc, "operation-cycle.excalidraw")
    print(f"записано {path} ({len(doc['elements'])} елементів)\nперевірка:")
    base.validate(doc)