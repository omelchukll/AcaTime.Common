#!/usr/bin/env python3
"""
Генератор схеми сім'ї розбиття — рис. 3.2.

Джерела: чернетка §3.2, розділ «Три шари верифікації», перший шар
(`docs/thesis/drafts/3.2-delta-ocinka.md`). Джерела в доповіді немає.

Схема має показати механізм першого шару: коли правило вперше підключається до
дешевої оцінки, для нього перебирається повний перелік можливих розбиттів. Для
кожного будується таблиця клітинок і перевіряється, чи дає сума клітинок те саме
значення, що повний перерахунок. Якщо ні — правило переходить до повного
перерахунку: коректно, просто повільніше.

Сім розбиттів узяті з чернетки (§3.2, перший шар):
    за групою дисциплін, за варіантом підгрупи, за підгрупою,
    за групою студентів, за викладачем, за роком курсу.

Числа з чернетки: перевірка варта десятків мілісекунд на правило і виконується
один раз на початковому стані.

Запуск:
    python3 docs/thesis/figures/make-split-family-diagram.py

Результат:
    docs/thesis/figures/split-family.excalidraw
"""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import excalidraw_base as base
from excalidraw_base import (STYLE, GREY, arrow, diamond, label, polyline,
                             rect, text)

# --- геометрія (усі координати кратні 10) --------------------------------

CANVAS_W = 1320
MARGIN = 60
FULL_W = CANVAS_W - 2 * MARGIN

TITLE_Y, SUB_Y = 30, 80

FAMILY = (60, 140, 420, 380)
ROW_X, ROW_W, ROW_H, ROW0, ROW_STEP = 80, 380, 40, 190, 50

QUESTION = (550, 160)
CHECK = (620, 210, 240, 200)

ACCEPT = (940, 240, 320, 140)
REJECT_LANE = 470

REJECT_ALL = (60, 570, 420, 120)

NOTE_Y = 710
LEGEND_Y = 800

SPLITS = [
    "за групою дисциплін",
    "за варіантом підгрупи",
    "за підгрупою",
    "за групою студентів",
    "за викладачем",
    "за роком курсу",
]

LEGEND = [
    (GREY, "варіант розбиття\nсімейства", False),
    ("transparent", "повернення до\nнаступного варіанта", True),
    (STYLE["green_bg"], "прийняте розбиття:\nдешева оцінка активна", False),
]


def build():
    base.reset_seeds()          # щоб перегенерування не бруднило diff
    els = [
        text(MARGIN, TITLE_Y, FULL_W,
             "Сім'я розбиття, що перевіряється", size=26),
        text(MARGIN, SUB_Y, FULL_W,
             "Перший шар перевірки: правило активується лише тоді, коли для "
             "якогось розбиття сума клітинок дорівнює повному перерахунку.",
             size=17),
    ]

    # --- сім'я розбиття ---
    els.append(rect(*FAMILY, "transparent", stroke_width=1))
    els.append(text(80, 150, 380,
                    "сім'я розбиття: шість варіантів", size=17))
    for i, name in enumerate(SPLITS):
        top = ROW0 + i * ROW_STEP
        els.append(rect(ROW_X, top, ROW_W, ROW_H, GREY))
        els.append(label(ROW_X, top, ROW_W, ROW_H, f"{i + 1}. {name}",
                         size=16, align="left"))

    # --- перевірка ---
    els.append(text(*QUESTION, 340,
                    "перевірка кожного розбиття:\n"
                    "сума клітинок = повний перерахунок?", size=14,
                    align="center"))
    els.append(diamond(*CHECK, GREY))
    els.append(label(*CHECK, "?", size=28))
    els.append(arrow(FAMILY[0] + FAMILY[2], 310, CHECK[0], 310))
    els.append(text(492, 268, 120, "кожне\nрозбиття", size=13))

    # --- так: прийнято ---
    els.append(arrow(CHECK[0] + CHECK[2], 310, ACCEPT[0], 310))
    els.append(text(872, 268, 60, "так", size=16))
    els.append(rect(*ACCEPT, STYLE["green_bg"]))
    els.append(label(*ACCEPT,
                     "прийнято: правило декомпонується,\n"
                     "активується деша оцінка\n(після двох наступних шарів)",
                     size=16))

    # --- ні: наступне сімейство ---
    mid = CHECK[0] + CHECK[2] // 2
    els.append(polyline([(mid, CHECK[1] + CHECK[3]), (mid, REJECT_LANE),
                         (FAMILY[0] + FAMILY[2], REJECT_LANE)], dashed=True))
    els.append(text(mid + 10, 420, 60, "ні", size=16))
    els.append(text(496, 484, 300,
                    "і так для кожного наступного варіанта", size=13))

    # --- ні і для останнього: повний перерахунок ---
    els.append(arrow(270, FAMILY[1] + FAMILY[3], 270, REJECT_ALL[1]))
    els.append(text(280, 526, 120, "ні", size=16))
    els.append(rect(*REJECT_ALL, GREY))
    els.append(label(*REJECT_ALL,
                     "усі розбиття відхилились:\n"
                     "правило не декомпонується\nі далі рахується повністю", size=16))

    # --- коментарі ---
    els.append(text(ACCEPT[0], 400, ACCEPT[2],
                    "перевірка варта десятків мілісекунд\n"
                    "на правило і виконується один раз\n"
                    "на початковому стані", size=13))
    els.append(text(ACCEPT[0], 470, ACCEPT[2],
                    "коректно, просто повільніше: правило\n"
                    "позначається як таке, що не декомпонується,\n"
                    "і більше не повертається до дешевої оцінки", size=13))

    # --- висновок ---
    els.append(text(MARGIN, NOTE_Y, FULL_W,
                    "Прийняте розбиття перевіряється ще двома шарами: "
                    "дванадцятьма пробними мутаціями,\n"
                    "а потім звіркою з повним перерахунком під час пошуку "
                    "(рис. 3.3).", size=16))

    els += base.legend(MARGIN, LEGEND_Y, FULL_W, LEGEND)
    return base.new_doc(els)


if __name__ == "__main__":
    doc = build()
    path = base.save(doc, "split-family.excalidraw")
    print(f"записано {path} ({len(doc['elements'])} елементів)\nперевірка:")
    base.validate(doc)