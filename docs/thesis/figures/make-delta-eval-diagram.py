#!/usr/bin/env python3
"""
Генератор схеми дельта-оцінки — рис. 3.1.

Джерела: чернетка §3.2 (`docs/thesis/drafts/3.2-delta-ocinka.md`). Ключове, що
схема має донести: оцінюється не весь розклад, а лише та клітинка, що змінилася,
і саме тому деша оцінка не може видавати підсумкове значення цільової функції.

Джерела тверджень у чернетці:
  * одиниця розбиття — пара «володілець, дата», де володільцем є група
    студентів, викладач або дисципліна певної групи (§3.2);
  * зріз містить лише слоти потрібної одиниці за потрібну дату, фільтруються
    навіть самі групи, щоб спільні аудиторії та викладачі не протікали між
    зрізами (§3.2);
  * зрізи не копіюють дані, а посилаються на них, тому вартість одного зрізу
    близька до нуля (§3.2);
  * підсумок завжди береться з повного перерахунку тим самим кодом, що й до
    оптимізації; дешева оцінка потрібна лише для порівняння кандидатів між
    собою (§3.2, розділ «Точність результату»);
  * числа: дельта 0,065-1,19 мс, повний перерахунок 0,48-12,07 мс, середнє
    прискорення 9,2 рази (сезон 13) та 10,1 рази (сезон 3), вартість клітинки
    3,4-34 мкс, за запуск близько 50 операцій (§3.2).

Гліфи: Σ Greek — у Excalifont є; ×, ≈, ·, —, ≤ не використовуємо, бо покриття
шрифту їх не гарантує (див. README розділу «Стиль»).

Запуск:
    python3 docs/thesis/figures/make-delta-eval-diagram.py

Результат:
    docs/thesis/figures/delta-eval.excalidraw
"""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import excalidraw_base as base
from excalidraw_base import (STYLE, DomainGrid, GREY, arrow, label, polyline,
                             rect, text)

# --- геометрія (усі координати кратні 10) --------------------------------

CANVAS_W = 1320
MARGIN = 60
FULL_W = CANVAS_W - 2 * MARGIN

TITLE_Y, SUB_Y = 30, 80

# ліва панель: повний сезон. Крок сітки (90+10) і (50+10) тримає комірки
# на сітці з кроком 10 — інакше перевірка ламається на координатах.
LF = (60, 140, 520, 330)
GRID = dict(x=80, y=190, cols=3, rows=3, cell_w=90, cell_h=50, gap=10,
            row_header_w=130, header_h=30)
DATES = ["01.09", "02.09", "03.09"]
OWNERS = ["група студентів", "викладач", "дисципліна групи"]
CHANGED = (0, 2)          # змінений слот: група студентів, 03.09

# права панель: зріз однієї клітинки
RF = (700, 140, 560, 330)
SLICE = (720, 190, 280, 130)
SLICE_CELL = (740, 250, 100, 50)

# ланцюг внеску та підсумку
CONTRIB = (700, 500, 280, 80)
SUM_BLOCK = (1020, 500, 240, 80)
EQUAL = (60, 500, 560, 130)
JOIN_Y = 670

NOTE_Y = 700
LEGEND_Y = 830

LEGEND = [
    (STYLE["green_bg"], "внесок клітинки\nі підсумок", False),
    (STYLE["red_bg"], "змінений слот,\nвнесок якого змінився", False),
    (GREY, "зріз сезону за однією\nодиницею «володілець, дата»", False),
]


def full_season_grid():
    """Повний сезон як таблиця «володілець × дата»: суцільна заливка."""
    grid = DomainGrid(dates=DATES, pairs=OWNERS, **GRID)
    spans = {(r, c): ("changed" if (r, c) == CHANGED else "healthy")
             for r in range(grid.rows) for c in range(grid.cols)}
    els = grid.headers(size=14)
    els += grid.cells(spans, size=18, labels={CHANGED: "A"},
                      emphasis={CHANGED})
    return els


def build():
    base.reset_seeds()          # щоб перегенерування не бруднило diff
    els = [
        text(MARGIN, TITLE_Y, FULL_W,
             "Дельта-оцінка: перераховується лише змінена клітинка", size=26),
        text(MARGIN, SUB_Y, FULL_W,
             "Оцінювання кандидатів було вузьким місцем пошуку; прискорене "
             "оцінювання рахує ту саму хромосому, але лише по клітинках, які "
             "змінилися.", size=17),
    ]

    # --- 1. повний сезон ---
    els.append(rect(*LF, "transparent", stroke_width=1))
    els.append(text(LF[0] + 20, LF[1] + 12, LF[2] - 40,
                    "1. Повний сезон: клітинка = пара\n"
                    "«володілець, дата»", size=17))
    els += full_season_grid()
    els.append(text(80, 400, 480,
                    "повний перерахунок: перебір усіх занять сезону,\n"
                    "десятки мс на правило, за запуск близько 50 операцій",
                    size=15))

    # --- 2. зріз однієї клітинки ---
    els.append(rect(*RF, "transparent", stroke_width=1))
    els.append(text(RF[0] + 20, RF[1] + 12, RF[2] - 40,
                    "2. Прискорена оцінка: рахується одна клітинка", size=17))
    els.append(rect(*SLICE, GREY))
    els.append(text(SLICE[0] + 20, SLICE[1] + 10, SLICE[2] - 40,
                    "зріз: слоти одного\nволодільця за одну дату", size=13))
    els.append(rect(*SLICE_CELL, STYLE["red_bg"]))
    els.append(label(*SLICE_CELL, "A", size=18))
    els.append(text(1010, 195, 240,
                    "решта сезону тут\nне рахується;\n"
                    "фільтруються й самі\nгрупи: спільні аудиторії\n"
                    "та викладачі не протікають\nміж зрізами", size=12))
    els.append(text(800, 340, 440,
                    "дані не копіюються: зріз лише звужує відповідь,\n"
                    "тому вартість одного зрізу близька до нуля", size=14))

    # стрілка «рахується лише ця клітинка»: змінена комірка -> зріз
    cell_x = GRID["x"] + GRID["row_header_w"] + CHANGED[1] * 100
    cell_y = GRID["y"] + GRID["header_h"]
    els.append(arrow(cell_x + GRID["cell_w"], cell_y + GRID["cell_h"] // 2,
                     SLICE[0], cell_y + GRID["cell_h"] // 2))
    els.append(text(cell_x + GRID["cell_w"] + 10, 253, 210,
                    "перераховується лише\nця клітинка", size=13))

    # --- внесок клітинки і підсумок ---
    els.append(arrow(760, SLICE[1] + SLICE[3], 760, CONTRIB[1]))
    els.append(rect(*CONTRIB, GREY))
    els.append(label(*CONTRIB, "внесок цієї клітинки", size=16))
    els.append(arrow(CONTRIB[0] + CONTRIB[2], 540, SUM_BLOCK[0], 540))
    els.append(rect(*SUM_BLOCK, STYLE["green_bg"]))
    els.append(label(*SUM_BLOCK, "Σ внесків усіх клітинок", size=16))

    # --- підсумок, який повертається алгоритму ---
    els.append(polyline([(SUM_BLOCK[0] + 120, SUM_BLOCK[1] + SUM_BLOCK[3]),
                         (SUM_BLOCK[0] + 120, JOIN_Y),
                         (340, JOIN_Y), (340, EQUAL[1] + EQUAL[3])]))
    els.append(text(660, 620, 460,
                    "збігається з повним перерахунком:\n"
                    "перевіряється на третьому шарі (рис. 3.3)", size=14))

    els.append(rect(*EQUAL, STYLE["green_bg"]))
    els.append(text(90, 520, 500, "Σ = повний_розрахунок", size=22))
    els.append(text(90, 560, 500,
                    "підсумок, який повертається алгоритму, береться\n"
                    "із повного перерахунку тим самим кодом,\n"
                    "що й до впровадження оптимізації", size=15))

    # --- висновки з вимірювань ---
    els.append(text(MARGIN, NOTE_Y, FULL_W,
                    "Дешева оцінка не видає підсумкового значення цільової "
                    "функції: вона застосовується лише там,\n"
                    "де важливий порядок кандидатів, а не абсолютне значення.",
                    size=16))
    els.append(text(MARGIN, NOTE_Y + 50, FULL_W,
                    "Виміряно: дельта 0,065-1,19 мс проти 0,48-12,07 мс "
                    "повного перерахунку, середнє прискорення\n"
                    "9,2 рази (сезон 13) та 10,1 рази (сезон 3); вартість "
                    "однієї клітинки 3,4-34 мкс.", size=16))

    els += base.legend(MARGIN, LEGEND_Y, FULL_W, LEGEND)
    return base.new_doc(els)


if __name__ == "__main__":
    doc = build()
    path = base.save(doc, "delta-eval.excalidraw")
    print(f"записано {path} ({len(doc['elements'])} елементів)\nперевірка:")
    base.validate(doc)