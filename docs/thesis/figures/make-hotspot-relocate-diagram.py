#!/usr/bin/env python3
"""
Генератор схеми операції hotspot-relocate — рис. 2.6.

Джерела в доповіді немає, схему намальовано заново за текстом розділу 2.5
і за кодом `Individual.TryHotspotRelocate`
(Acatime.Algorithm.Genetic/Models/Genetic/Individual.cs:1624).

Ключова відмінність від решти операцій, яку схема має донести: серія обирається
НЕ випадково. Спершу рушій оцінювання повертає 8 найгарячіших комірок — тих,
де порушення м'яких умов дає найбільший внесок у цільову функцію. Далі до
перенесення беруться серії, що зачіпають ці комірки, і для кожної
перебирається до 25 доменів.

Кольори, шрифт і roughness — зі спільного STYLE (excalidraw_base.py). Каркас
такий самий, як у chain-relocate: панель + сітка доменів зліва, пояснення
праворуч. Червоному тут дісталася лише застосована зміна (новий домен
серії), а гарячі комірки позначені сірим із «!» — щоб не плутати проблемне
місце з уже внесеною зміною.

Запуск:
    python3 docs/thesis/figures/make-hotspot-relocate-diagram.py

Результат:
    docs/thesis/figures/hotspot-relocate.excalidraw
"""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import excalidraw_base as base
from excalidraw_base import STYLE, DomainGrid, arrow, rect, text

# --- геометрія (усі координати кратні 10) --------------------------------

COLS, ROWS = 5, 4                 # 5 дат × 4 пари
CELL_W, CELL_H, GAP = 90, 50, 10
HEADER_H, ROW_HEADER_W = 30, 70
PAD_X, PAD_TOP, CAPTION_GAP = 20, 20, 10

GRID_W = ROW_HEADER_W + COLS * CELL_W + (COLS - 1) * GAP        # 560
GRID_H = HEADER_H + ROWS * CELL_H + (ROWS - 1) * GAP             # 260
PANEL_X = 60
COL_X = PANEL_X + PAD_X                                          # 80
PANEL_W = GRID_W + 2 * PAD_X                                     # 600
PANEL_H = 330
CENTER_X = PANEL_X + PANEL_W // 2                                # 360
TXT_X, TXT_W = 700, 560
CANVAS_W = 1320

TITLE_Y, SUB_Y, PANEL_STEP = 30, 80, 40
P1_Y = 130
P2_Y = P1_Y + PANEL_H + PANEL_STEP                               # 500
P3_Y = P2_Y + PANEL_H + PANEL_STEP                               # 870
RESULT_Y, RESULT_H = P3_Y + PANEL_H + 40, 80                     # 1240
LEGEND_Y = RESULT_Y + RESULT_H + 40                              # 1360
NOTE_Y = LEGEND_Y + 50                                           # 1410

# --- розклад: 5 дат × 4 пари ---------------------------------------------
# A — пара 1, дати 2-4; B — пара 2, дати 1-3; C — пара 3, дати 4-5;
# D — пара 4, дати 1-3; E — пара 4, дата 5. Решта комірок вільні.

SERIES = {
    "A": [(0, 1), (0, 2), (0, 3)],
    "B": [(1, 0), (1, 1), (1, 2)],
    "C": [(2, 3), (2, 4)],
    "D": [(3, 0), (3, 1), (3, 2)],
    "E": [(3, 4)],
}
A_OLD = SERIES["A"]
A_NEW = [(2, 0), (2, 1), (2, 2)]        # вільні комірки пари 3, дати 1-3

# внески в цільову функцію: найбільші вісім — це «гарячі» комірки
CONTRIB = {
    (0, 1): 310, (0, 2): 280, (0, 3): 240,
    (1, 0): 260, (1, 1): 300, (1, 2): 220,
    (2, 3): 90, (2, 4): 70,
    (3, 0): 120, (3, 1): 260, (3, 2): 110,
    (3, 4): 250,
}
HOT = [cell for cell, value in CONTRIB.items() if value >= 220]   # рівно 8
assert len(HOT) == 8, len(HOT)


def spans(occupied, hot=()):
    """Заповнює решту комірок вільними доменами (сірий)."""
    filled = {cell: "free" for r in range(ROWS) for c in range(COLS)
              if (cell := (r, c)) not in occupied}
    filled.update(occupied)
    for cell in hot:
        filled[cell] = "hot"
    return filled


def letters(mapping):
    """{комірка: літера серії} або {комірка: напис із «!».}"""
    return dict(mapping)


LABELS_1 = letters([(cell, f"{CONTRIB[cell]}!") for cell in HOT] +
                   [(cell, str(CONTRIB[cell]))
                    for cell in CONTRIB if cell not in HOT])

LABELS_2 = letters([(cell, name) for name, cells in SERIES.items()
                    for cell in cells])

SPANS_1 = spans({cell: "healthy" for cell in CONTRIB}, HOT)
SPANS_2 = spans({cell: "healthy" for cell in CONTRIB}, HOT)
SPANS_3 = spans({cell: "changed" for cell in A_NEW} |
                {cell: "healthy" for cell in CONTRIB if cell not in A_OLD} |
                {cell: "vacant" for cell in A_OLD})
LABELS_3 = letters([(cell, name) for name, cells in SERIES.items()
                    for cell in cells if cell not in A_OLD] +
                   [(cell, "A") for cell in A_NEW])

STAGES = [
    (P1_Y, SPANS_1, LABELS_1, "Розклад і внески в цільову функцію",
     "1. Внески в цільову функцію\n"
     "Кожна зайнята комірка має власний внесок у штраф\n"
     "за м'які умови. 8 найбільших внесків — це «гарячі»\n"
     "комірки; саме їх операція зачіпає першими."),
    (P2_Y, SPANS_2, LABELS_2,
     "Кандидати на перенесення: A, B, E (жирний контур — серія A)",
     "2. Вибір серії не випадковий\n"
     "До перенесення беруться ті серії, що зачіпають\n"
     "гарячі комірки. На схемі виділено серію A: усі три\n"
     "її комірки гарячі."),
    (P3_Y, SPANS_3, LABELS_3, "Після перенесення серії A",
     "3. Перебір доменів: до 25 на серію\n"
     "Для кожного кандидата перевіряються до 25 доменів,\n"
     "і береться той, що дає найбільший приріст оцінки.\n"
     "Програні варіанти повертаються на місце одразу."),
]

LEGEND = [
    (STYLE["green_bg"], "занятий домен", False),
    (base.GREY, "гаряча комірка:\nнайбільший внесок (!)", False),
    ("transparent", "вільний домен", False),
    ("transparent", "звільнений домен\n(пунктир)", True),
    (STYLE["red_bg"], "обраний новий\nдомен серії", False),
]


def panel(y, spans_map, labels, caption, explanation, accent=False):
    els = [rect(PANEL_X, y, PANEL_W, PANEL_H, "transparent", stroke_width=1)]

    grid = DomainGrid(COL_X, y + PAD_TOP, COLS, ROWS, CELL_W, CELL_H, GAP,
                      HEADER_H, ROW_HEADER_W)
    els += grid.headers()
    # акцент: комірки серії A мають жирніший контур
    els += grid.cells(spans_map, labels=labels, size=16,
                      emphasis=A_OLD if accent else ())

    els.append(text(COL_X, y + PAD_TOP + GRID_H + CAPTION_GAP, GRID_W, caption,
                    size=17, align="center"))

    th = int(17 * 1.25) * (explanation.count("\n") + 1)
    els.append(text(TXT_X, y + (PANEL_H - th) // 2, TXT_W, explanation, size=17))
    return els


def build():
    base.reset_seeds()          # щоб перегенерування не бруднило diff
    els = [
        text(PANEL_X, TITLE_Y, CANVAS_W - PANEL_X,
             "Операція hotspot-relocate: перенесення за найгарячими комірками",
             size=26),
        text(PANEL_X, SUB_Y, CANVAS_W - PANEL_X,
             "Єдина цільова операція: серію призначає не випадок, а рушій "
             "оцінювання.", size=17),
    ]

    for i, (y, spans_map, labels, caption, explanation) in enumerate(STAGES):
        els += panel(y, spans_map, labels, caption, explanation,
                     accent=(i == 1))
        if i < len(STAGES) - 1:
            els.append(arrow(CENTER_X, y + PANEL_H,
                             CENTER_X, y + PANEL_H + PANEL_STEP))

    # результат операції
    els.append(arrow(CENTER_X, P3_Y + PANEL_H, CENTER_X, RESULT_Y))
    els.append(rect(PANEL_X, RESULT_Y, CANVAS_W - 2 * PANEL_X, RESULT_H,
                    STYLE["green_bg"]))
    els.append(text(PANEL_X + 30, RESULT_Y + 14, CANVAS_W - 2 * PANEL_X - 60,
                    "Переможець застосовується до одного клону: в популяцію "
                    "потрапляє лише він, тому невдалі перебирання\n"
                    "не залишають пошкодженого розкладу. "
                    "Бюджет операції — 30 мс.",
                    size=17))

    # умовні позначення
    els += base.legend(PANEL_X, LEGEND_Y, CANVAS_W - PANEL_X, LEGEND)

    els.append(text(PANEL_X, NOTE_Y, CANVAS_W - PANEL_X,
                    "Гарячі комірки визначаються декомпозицією внеску: операція не знає правил, які їх спричинили,\n"
                    "і тому працює з будь-яким набором користувацьких скриптів.",
                    size=15))

    return base.new_doc(els)


if __name__ == "__main__":
    doc = build()
    path = base.save(doc, "hotspot-relocate.excalidraw")
    print(f"записано {path} ({len(doc['elements'])} елементів)\nперевірка:")
    base.validate(doc)