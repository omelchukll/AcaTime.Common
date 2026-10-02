#!/usr/bin/env python3
"""
Генератор схеми індексу зайнятості — рис. 3.4.

Джерела: чернетка §3.3, розділ «Індекс зайнятості»
(`docs/thesis/drafts/3.3-tochnist.md`). Джерела в доповіді немає.

Схема показує головне: новий шлях не замінював старий, а працював поруч із ним.
Тому центральна частина схеми — таблиця порівняння: один рядок на одну перевірку,
два стовпці відповідей, рядок зелений, коли відповіді збіглися, і червоний, коли
розійшлися. Лічильник зверху.

Ключові твердження чернетки:
  * питання — «чи зайнятий викладач у цю дату та пару»;
  * старий шлях — пошук у словнику призначень, новий — бітові масиви для
    викладачів і лічильники для груп, які копіюються разом з особиною;
  * для груп потрібні лічильники, бо підгрупи однієї групи можуть легально
    зайняти той самий часовий проміжок: спільний біт зтирав би присутність
    другого заняття, і наступна перевірка вирішила б, що місце вільне;
  * за всі перевірені запуски виконано понад 14 млн порівнянь двох відповідей;
  * у більшості запусків розбіжностей немає взагалі або їх одиниці на сотні
    тисяч перевірок, що відповідає випадковому зміщенню лічильника на стиках
    розміщення; але у частині запусків розбіжність становила 70-75% перевірок;
  * причиною був справжній дефект: коди розміщення перевизначалися, а старі не
    скидалися, тож індекс посилався на позиції, які не відповідали жодному
    заняттю; виправлення — скидати коди при застосуванні генома;
  * залишився рідкісний випадок втрати одного біта, зафіксований як відкрите
    питання, а не як виправлене.

Приклад у таблиці відтворює саме цей дефект: на четвертій перевірці старий шлях
каже «зайнято», а індекс, який читав застарілий код розміщення, каже «вільно».

Червоний тут означає «розбіжність», а не застосовану зміну розкладу.

Запуск:
    python3 docs/thesis/figures/make-occupancy-index-diagram.py

Результат:
    docs/thesis/figures/occupancy-index.excalidraw
"""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import excalidraw_base as base
from excalidraw_base import (STYLE, GREY, WHITE, arrow, label, rect, text)

# --- геометрія (усі координати кратні 10) --------------------------------

CANVAS_W = 1320
MARGIN = 60
FULL_W = CANVAS_W - 2 * MARGIN

TITLE_Y, SUB_Y = 30, 80

QUESTION = (MARGIN, 130, FULL_W, 50)

COUNTER = (MARGIN, 200, 400, 60)

TABLE_X, TABLE_Y, TABLE_W = 60, 290, 740
HEAD_H = 60
ROW_H, ROW_GAP = 40, 10

COL_CHECK = TABLE_X + 20
COL_DICT = TABLE_X + 260
COL_INDEX = TABLE_X + 500
CELL_W, CELL_H = 200, 30

SOURCES = (840, 200, 420, 60)          # два джерела відповіді
BITS = (840, 300, 420, 150)

FINDING = (840, 500, 420, 120)
GROUPS = (840, 640, 420, 110)

NOTE_Y = 780
LEGEND_Y = 850

# перевірка -> (відповідь словника, відповідь індексу, збіг?)
CHECKS = [
    ("викладач 1, пара 1", 1, 1, True),
    ("викладач 1, пара 2", 0, 0, True),
    ("викладач 2, пара 1", 1, 1, True),
    ("викладач 2, пара 2", 1, 0, False),     # застарілий код розміщення
    ("викладач 3, пара 1", 0, 0, True),
    ("викладач 3, пара 2", 1, 1, True),
    ("викладач 1, пара 3", 0, 0, True),
    ("викладач 4, пара 1", 1, 1, True),
]

LEGEND = [
    (STYLE["green_bg"], "відповіді збіглися", False),
    (STYLE["red_bg"], "лічильник розбіжностей\nзбільшився", False),
    (STYLE["green_bg"], "біт = 1\nмісце зайняте", False),
    (WHITE, "біт = 0\nмісце вільне", False),
]


def answer_cell(x, y, w, value, match):
    """Клітинка відповіді: зелена, коли збіглися, червона, коли ні."""
    bg = STYLE["green_bg"] if match else STYLE["red_bg"]
    els = [rect(x, y, w, CELL_H, bg)]
    els.append(label(x, y, w, CELL_H,
                     "так" if value else "ні", size=16))
    return els


def build():
    base.reset_seeds()          # щоб перегенерування не бруднило diff
    els = [
        text(MARGIN, TITLE_Y, FULL_W,
             "Індекс зайнятості: біти проти словника", size=26),
        text(MARGIN, SUB_Y, FULL_W,
             "Новий шлях не замінював старий, а працював поруч із ним: обидві "
             "відповіді рахувалися,\nпорівнювалися, а лічильник "
             "розбіжностей зростав на кожній незгоді.", size=17),
    ]

    # --- питання ---
    els.append(rect(*QUESTION, GREY))
    els.append(label(*QUESTION,
                     "одне й те саме питання на кожну перевірку: "
                     "чи зайнятий викладач у цю дату та пару", size=17))

    # --- лічильник зверху ---
    els.append(rect(*COUNTER, STYLE["red_bg"]))
    els.append(label(*COUNTER,
                     "лічильник розбіжностей:\nзростає на кожній незгоді",
                     size=15))

    # --- таблиця порівняння ---
    els.append(text(COL_CHECK, TABLE_Y, 220, "перевірка", size=15))
    els.append(text(COL_DICT, TABLE_Y, CELL_W, "словник призначень", size=15,
                    align="center"))
    els.append(text(COL_INDEX, TABLE_Y, CELL_W, "індекс зайнятості", size=15,
                    align="center"))
    els.append(text(TABLE_X + 20, TABLE_Y + 30, TABLE_W - 40,
                    "старий шлях: пошук у словнику      "
                    "новий шлях: біти", size=13))
    els.append(rect(TABLE_X, TABLE_Y + HEAD_H, TABLE_W, 10, GREY))

    row_top = TABLE_Y + HEAD_H + 20
    for i, (name, dict_val, index_val, match) in enumerate(CHECKS):
        y = row_top + i * (ROW_H + ROW_GAP)
        els.append(text(COL_CHECK, y + 8, 220, name, size=15))
        els += answer_cell(COL_DICT, y, CELL_W, dict_val, match)
        els += answer_cell(COL_INDEX, y, CELL_W, index_val, match)

    # --- два джерела відповіді праворуч ---
    els.append(rect(*SOURCES, "transparent", stroke_width=1))
    els.append(label(*SOURCES,
                     "обидва рахуються одночасно,\n"
                     "тому перевірка справжня, а не самооцінка", size=14))

    els.append(rect(*BITS, "transparent", stroke_width=1))
    els.append(text(BITS[0] + 20, BITS[1] + 12, BITS[2] - 40,
                    "індекс: бітовий масив", size=16))
    els.append(text(BITS[0] + 20, BITS[1] + 45, BITS[2] - 40,
                    "1 = зайнято, 0 = вільно;\nкопіюється разом з особиною",
                    size=13))
    for i, v in enumerate([1, 1, 0, 1, 0, 0, 1, 0]):
        x = BITS[0] + 20 + i * 50
        els.append(rect(x, 410, 40, 40,
                        STYLE["green_bg"] if v else WHITE))
        els.append(label(x, 410, 40, 40, str(v), size=15))

    # --- знахідка ---
    els.append(rect(*FINDING, STYLE["red_bg"]))
    els.append(label(*FINDING,
                     "70-75% перевірок у частині запусків:\n"
                     "коди розміщення перевизначалися,\n"
                     "а старі не скидалися, тож індекс\n"
                     "посилався на позиції, що не відповідали\n"
                     "жодному заняттю", size=13))
    # стрілка від конкретної розбіжності в таблиці до знахідки
    bad = TABLE_Y + HEAD_H + 20 + 3 * (ROW_H + ROW_GAP)
    els.append(arrow(COL_INDEX + CELL_W, bad + CELL_H // 2, FINDING[0],
                     bad + CELL_H // 2))

    # --- чому для груп лічильники, а не біти ---
    els.append(rect(*GROUPS, GREY))
    els.append(text(GROUPS[0] + 20, GROUPS[1] + 12, GROUPS[2] - 40,
                    "чому для груп лічильники, а не біти", size=15))
    els.append(text(GROUPS[0] + 20, GROUPS[1] + 45, GROUPS[2] - 40,
                    "підгрупи однієї групи можуть легально\n"
                    "зайняти той самий часовий проміжок:\n"
                    "спільний біт зтирав би присутність\n"
                    "другого заняття", size=13))

    # --- підсумок ---
    els.append(text(MARGIN, NOTE_Y, FULL_W,
                    "Понад 14 млн порівнянь за всі перевірені запуски. У "
                    "більшості запусків розбіжностей немає взагалі\nабо їх "
                    "одиниці на сотні тисяч, що відповідає випадковому "
                    "зміщенню лічильника на стиках розміщення. Після виправлення "
                    "показник\nнульових розбіжностей став сталим; залишився "
                    "рідкісний випадок втрати одного біта, зафіксований як "
                    "відкрите питання.", size=15))

    els += base.legend(MARGIN, LEGEND_Y, FULL_W, LEGEND)
    return base.new_doc(els)


if __name__ == "__main__":
    doc = build()
    path = base.save(doc, "occupancy-index.excalidraw")
    print(f"записано {path} ({len(doc['elements'])} елементів)\nперевірка:")
    base.validate(doc)