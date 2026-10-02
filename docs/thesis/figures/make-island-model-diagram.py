#!/usr/bin/env python3
"""
Генератор схеми моделі островів — рис. 2.12.

Джерела в доповіді немає, схему намальовано за текстом розділу 2.7 і за кодом:
  * `GeneticScheduleAlgorithmUnit.EvaluatePopulations` (:1413) — пул це
    найкраща особина КОЖНОЇ мітки лінії (`LineageTag`), а не кращі особини
    загалом;
  * нащадки успадковують мітку батька (:546-548, :562-564);
  * заповнення вільного слота — клон лідера з ІНШОЮ міткою (:600-613).

Головна думка, яку схема має донести: нащадки лідера не можуть витіснити слот
дослідника. Тому стрілка від нащадків лінії 1 у слот 2 обривається червоною
планкою.

Числа з конфігурації, яка використовується (AcaTime.ScheduleGenerator/
appsettings.json): InitialPopulationSize = 3 (послідовні запуски Default),
IntraBranchPopulationSize = 2 (пул — дві живі лінії з одного сіда),
HgtInterval = 10 (обмін раз на 10 ітерацій).

Кольори, шрифт і roughness — зі спільного STYLE (excalidraw_base.py).

Запуск:
    python3 docs/thesis/figures/make-island-model-diagram.py

Результат:
    docs/thesis/figures/island-model.excalidraw
"""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import excalidraw_base as base
from excalidraw_base import STYLE, GREY, arrow, ellipse, label, polyline, \
    rect, text

# --- геометрія (усі координати кратні 10) --------------------------------

CANVAS_W = 1320
MARGIN = 60

TITLE_Y, SUB_Y = 30, 80

SEED_X, SEED_Y, SEED_W, SEED_H = 400, 130, 520, 80

ISL_X, ISL_Y, ISL_W, ISL_H = 100, 250, 420, 300
ISL2_X = 800
BLOCK_W, BLOCK_H = 360, 50
BLOCK_DX, BLOCK_DY = 30, 50

LINK_Y = 600

POOL_X, POOL_Y, POOL_W, POOL_H = MARGIN, 650, 1120, 230
SLOT_Y, SLOT_H = 700, 90
SLOT_W = 320
SLOT1_X, SLOT2_X = 180, 820
HGT_Y = 745
BIRTH_Y = 830

TERM_Y, TERM_H = 910, 70
LEGEND_Y = 1030
NOTE_Y = 1090

ISLANDS = [
    (ISL_X, "Острів A — мітка лінії 1", "нащадки: мітка 1"),
    (ISL2_X, "Острів B — мітка лінії 2", "нащадки: мітка 2"),
]

LEGEND = [
    (STYLE["green_bg"], "лідер або найкраща\nособа лінії", False),
    (GREY, "крок пошуку\nвсередині острова", False),
    ("transparent", "зворотний шлях: цикл,\nобмін, перехід (пунктир)", True),
    (STYLE["red_bg"], "заборонений шлях:\nслот належить мітці", False),
]


def island(x, caption, offspring):
    """Панель острова: лідер → цикл операцій → нащадки → назад відбір."""
    block_x = x + BLOCK_DX
    mid = x + ISL_W // 2
    els = [rect(x, ISL_Y, ISL_W, ISL_H, "transparent", stroke_width=1),
           text(x + 20, ISL_Y + 12, ISL_W - 40, caption, size=17)]

    for i, (bg, title) in enumerate(((STYLE["green_bg"], "лідер острова"),
                                     (GREY, "цикл операцій (розділ 2.5)"),
                                     (GREY, offspring))):
        top = ISL_Y + BLOCK_DY + i * (BLOCK_H + 30)
        els.append(rect(block_x, top, BLOCK_W, BLOCK_H, bg))
        els.append(label(block_x, top, BLOCK_W, BLOCK_H, title, size=16))
        if i < 2:
            els.append(arrow(mid, top + BLOCK_H, mid, top + BLOCK_H + 30))

    # відбір: найкраща особа цієї мітки повертається нагору
    lane = x + 15
    els.append(polyline([(block_x, ISL_Y + BLOCK_DY + 2 * (BLOCK_H + 30) + 25),
                         (lane, ISL_Y + BLOCK_DY + 2 * (BLOCK_H + 30) + 25),
                         (lane, ISL_Y + BLOCK_DY + 25),
                         (block_x, ISL_Y + BLOCK_DY + 25)],
                        dashed=True, head="end"))
    els.append(text(x + 25, ISL_Y + ISL_H - 34, ISL_W - 50,
                    "відбір: найкраща особа цієї мітки", size=14))
    return els


def build():
    base.reset_seeds()          # щоб перегенерування не бруднило diff
    els = [
        text(MARGIN, TITLE_Y, CANVAS_W - 2 * MARGIN,
             "Модель островів: слот на лінію, а не на особину", size=26),
        text(MARGIN, SUB_Y, CANVAS_W - 2 * MARGIN,
             "Кожна гілка тримає власний слот у пулі, а матеріал між гілками "
             "обмінюється подебдегу.", size=17),
    ]

    # --- сідо ---
    els.append(rect(SEED_X, SEED_Y, SEED_W, SEED_H, GREY))
    els.append(label(SEED_X, SEED_Y, SEED_W, SEED_H,
                     "Сідо: послідовні запуски алгоритму Default\n"
                     "(InitialPopulationSize = 3)", size=16))

    # --- гілки від сіда ---
    # стартуємо з двох різних точок нижньої грані сіда, щоб стрілки спиралися
    # на фігуру, а не висіли в повітрі
    for start_x, mid in ((560, 310), (760, 1010)):
        els.append(polyline([(start_x, SEED_Y + SEED_H), (start_x, 230),
                             (mid, 230), (mid, ISL_Y)], head="end"))

    # --- острови ---
    for x, caption, offspring in ISLANDS:
        els += island(x, caption, offspring)

    # --- острови -> пул ---
    els.append(polyline([(310, ISL_Y + ISL_H), (310, LINK_Y), (360, LINK_Y),
                         (360, POOL_Y)], head="end"))
    els.append(polyline([(1010, ISL_Y + ISL_H), (1010, LINK_Y), (960, LINK_Y),
                         (960, POOL_Y)], head="end"))

    # --- заборонений шлях: нащадки лінії 1 не можуть витіснити слот 2 ---
    els.append(polyline([(490, ISL_Y + BLOCK_DY + 2 * (BLOCK_H + 30) + 25),
                         (540, ISL_Y + BLOCK_DY + 2 * (BLOCK_H + 30) + 25),
                         (540, 620), (880, 620), (880, 630)],
                        dashed=True, head="end"))
    els.append(rect(850, 640, 60, 10, STYLE["red_bg"], sharp=True))
    els.append(text(560, 578, 340,
                    "слот 2 закріплений за міткою 2:\n"
                    "нащадки лінії 1 сюди не потрапляють", size=14))

    # --- пул ---
    els.append(rect(POOL_X, POOL_Y, POOL_W, POOL_H, "transparent",
                    stroke_width=1))
    els.append(text(POOL_X + 30, POOL_Y + 12, POOL_W - 60,
                    "Пул: два слоти — по одному на МІТКУ лінії "
                    "(IntraBranchPopulationSize = 2)", size=18))
    for x, title in ((SLOT1_X, "слот 1:\nнайкраща особа мітки 1"),
                     (SLOT2_X, "слот 2:\nнайкраща особа мітки 2")):
        els.append(rect(x, SLOT_Y, SLOT_W, SLOT_H, STYLE["green_bg"]))
        els.append(label(x, SLOT_Y, SLOT_W, SLOT_H, title, size=16))

    # обмін блоком дисципліни між лідерами
    els.append(arrow(SLOT1_X + SLOT_W, HGT_Y, SLOT2_X, HGT_Y, head="both"))
    els.append(text(SLOT1_X + SLOT_W, 700, SLOT2_X - SLOT1_X - SLOT_W,
                    "обмін блоком дисципліни\nраз на 10 ітерацій", size=14,
                    align="center"))

    # заповнення вільного слота: клон лідера з іншою міткою
    els.append(polyline([(340, SLOT_Y + SLOT_H), (340, BIRTH_Y),
                         (980, BIRTH_Y), (980, SLOT_Y + SLOT_H)],
                        dashed=True, head="end"))
    els.append(text(420, BIRTH_Y + 8, 520,
                    "заповнення вільного слоту: клон лідера отримує іншу мітку",
                    size=14, align="center"))

    # --- наступна ітерація ---
    els.append(arrow(660, POOL_Y + POOL_H, 660, TERM_Y))
    els.append(ellipse(490, TERM_Y, 340, TERM_H, STYLE["green_bg"]))
    els.append(label(490, TERM_Y, 340, TERM_H,
                     "Наступна ітерація:\nцикл операцій починається знову",
                     size=16))

    # --- висновки ---
    els.append(text(MARGIN, NOTE_Y, CANVAS_W - 2 * MARGIN,
                    "Відбір не скорочує популяцію до кращих особин загалом, а зберігає найкращу особину кожної мітки лінії: нащадки лідера не витісняють лінію, що досліджується.\n"
                    "Ефект: операцій, що не змінюють оцінку, було 140 — лишилося 6. Різноманітність тут не самоціль, а передумова: без відстаючої особини пересадці немає куди адресуватися.\n"
                    "Повний обмін між островами дав нуль: замість блоків дисциплін поширювалися покращення, і жодного разу перенесення не приймали.",
                    size=16))

    els += base.legend(MARGIN, LEGEND_Y, CANVAS_W - 2 * MARGIN, LEGEND)
    return base.new_doc(els)


if __name__ == "__main__":
    doc = build()
    path = base.save(doc, "island-model.excalidraw")
    print(f"записано {path} ({len(doc['elements'])} елементів)\nперевірка:")
    base.validate(doc)