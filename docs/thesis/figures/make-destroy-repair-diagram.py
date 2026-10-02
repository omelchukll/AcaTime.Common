#!/usr/bin/env python3
"""
Генератор блок-схеми операції destroy-repair — рис. 2.7.

Джерела в доповіді немає, схему намальовано заново за текстом розділу 2.5
і за кодом `Individual.TryDestroyRepair`
(Acatime.Algorithm.Genetic/Models/Genetic/Individual.cs:1371) та
`GeneticScheduleAlgorithmUnit.PopulationDestroyRepair` (:1361).

Нотація як у Visio-схемах доповіді (слайди 11-12): еліпс — початок,
прямокутник — процес, ромб — рішення. Головна риса схеми — зворотний шлях:
зіпсований стан не може потрапити в популяцію, тому обидва варіанти
відкидання повертають пошук у початкову точку.

Кольори, шрифт і roughness — зі спільного STYLE (excalidraw_base.py).

Запуск:
    python3 docs/thesis/figures/make-destroy-repair-diagram.py

Результат:
    docs/thesis/figures/destroy-repair.excalidraw
"""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import excalidraw_base as base
from excalidraw_base import GREY, STYLE, arrow, diamond, ellipse, label, \
    polyline, rect, text

# --- геометрія (усі координати кратні 10) --------------------------------

CANVAS_W = 1320

MX, MW = 480, 360                    # головна колонка
CX = MX + MW // 2                    # 660
DX, DW = 450, 420                    # ромби трохи ширші за колонку
LX, LW, LH = 170, 260, 80            # відкидання одразу (ліворуч)
RX, RW, RH = 1000, 260, 80           # відкидання після спуску (праворуч)
AX, AW, AH = MX, MW, 80              # прийнятий стан

TITLE_Y, SUB_Y = 30, 80
T1_Y, T1_H = 140, 70                 # початковий стан
DESTROY_Y, DESTROY_H = 250, 110      # руйнування
REPAIR_Y, REPAIR_H = 400, 110        # відновлення
MID_Y, MID_H = 550, 80               # проміжний стан
D1_Y, D1_H = 670, 140                # рішення: межа втрати
STEP_Y, STEP_H = 850, 80             # тимчасове прийняття
DESC_Y, DESC_H = 970, 110            # легкий спуск
D2_Y, D2_H = 1120, 140               # рішення: чи вище за початок
ACCEPT_Y = 1300                      # додати в популяцію
BUS_Y = 1440                         # шина зворотного шляху
LANE_OUTER, LANE_BUS = 60, 100       # дві вертикалі відкату
LEGEND_Y = BUS_Y + 60
NOTE_Y = LEGEND_Y + 60

GAP = 40

# блоки, усередині яких лежать комірки-смуги: для перевірки це контейнери
CONTAINERS = []

STRIP_CELL_W, STRIP_CELL_H, STRIP_GAP = 60, 34, 10
STRIP_N = 4
STRIP_X = MX + 50                    # кратно 10 — комірки тримають сітку


def strip(x, y, bg):
    """Смуга комірок усередині блоку: так видно, скільки саме серій
    зачіпає операція."""
    return [rect(x + i * (STRIP_CELL_W + STRIP_GAP), y, STRIP_CELL_W,
                 STRIP_CELL_H, bg) for i in range(STRIP_N)]


def process(y, h, title, bg=GREY, strip_bg=None, strip_dx=0, size=16):
    """Прямокутник-процес: підпис (за потреби вгорі) і смуга комірок.

    Блок із комірками усередині реєструємо контейнером — інакше перевірка
    порахує накладання прямокутників, хоча воно задумане.
    """
    block = rect(MX, y, MW, h, bg)
    CONTAINERS.append(block["id"])
    th = int(size * 1.25) * (title.count("\n") + 1)
    els = [block, text(MX + 20, y + (12 if strip_bg else (h - th) // 2),
                       MW - 40, title, size=size, align="center")]
    if strip_bg:
        # відступ підібрано так, щоб усі координати лишалися кратними 10
        els += strip(STRIP_X + strip_dx, y + h - 50, strip_bg)
    return els


def decision(y, title):
    return [diamond(DX, y, DW, D1_H, GREY),
            label(DX, y, DW, D1_H, title, size=17)]


def branch_label(x, y, s):
    return text(x, y, 60, s, size=16)


def build():
    base.reset_seeds()          # щоб перегенерування не бруднило diff
    els = [
        text(MX - 420, TITLE_Y, CANVAS_W - (MX - 420),
             "Операція destroy-repair: руйнування, відновлення і відкат",
             size=26),
        text(MX - 420, SUB_Y, CANVAS_W - (MX - 420),
             "Єдина операція, розрахована на вихід із локального оптимуму: "
             " зіпсований стан лише сходинка.", size=17),
    ]

    # --- початок ---
    els.append(ellipse(MX, T1_Y, MW, T1_H, STYLE["green_bg"]))
    els.append(label(MX, T1_Y, MW, T1_H,
                     "Початковий стан розкладу", size=17))
    els.append(arrow(CX, T1_Y + T1_H, CX, DESTROY_Y))

    # --- руйнування і відновлення ---
    els += process(DESTROY_Y, DESTROY_H,
                   "Руйнування:\nвилучено 4 пов'язані серії",
                   strip_bg=STYLE["red_bg"])
    els.append(arrow(CX, DESTROY_Y + DESTROY_H, CX, REPAIR_Y))
    els += process(REPAIR_Y, REPAIR_H,
                   "Відновлення: серії розміщено\nзаново, на перший валідний домен",
                   strip_bg=STYLE["red_bg"], strip_dx=20)
    els.append(arrow(CX, REPAIR_Y + REPAIR_H, CX, MID_Y))

    # --- оцінка проміжного стану ---
    els.append(rect(MX, MID_Y, MW, MID_H, GREY))
    els.append(label(MX, MID_Y, MW, MID_H,
                     "Проміжний стан:\nоцінка після відновлення", size=16))
    els.append(arrow(CX, MID_Y + MID_H, CX, D1_Y))

    # --- рішення про межу втрати ---
    els += decision(D1_Y, "Втрата не перевищує\nмежі прийняття?")
    els.append(arrow(DX, D1_Y + D1_H // 2, LX + LW, D1_Y + D1_H // 2))
    els.append(branch_label(DX + 10, D1_Y + 30, "Ні"))
    els.append(arrow(CX, D1_Y + D1_H, CX, STEP_Y))
    els.append(branch_label(CX + 15, D1_Y + D1_H + 8, "Так"))

    # відкидання одразу
    els.append(rect(LX, D1_Y + D1_H // 2 - LH // 2, LW, LH, GREY))
    els.append(label(LX, D1_Y + D1_H // 2 - LH // 2, LW, LH,
                     "Відкинути одразу:\nвтрата перевищена", size=16))

    # --- тимчасове прийняття і легкий спуск ---
    els.append(rect(MX, STEP_Y, MW, STEP_H, GREY))
    els.append(label(MX, STEP_Y, MW, STEP_H,
                     "Тимчасово прийнято:\nстан стає сходинкою", size=16))
    els.append(arrow(CX, STEP_Y + STEP_H, CX, DESC_Y))
    els += process(DESC_Y, DESC_H,
                   "Легкий спуск: 3 кроки,\nчергування коротких і довгих серій")
    els.append(arrow(CX, DESC_Y + DESC_H, CX, D2_Y))

    # --- рішення за результатом спуску ---
    els += decision(D2_Y, "Вдалося піднятися\nвище за початковий стан?")
    els.append(arrow(DX + DW, D2_Y + D1_H // 2, RX, D2_Y + D1_H // 2))
    els.append(branch_label(DX + DW + 20, D2_Y + 30, "Ні"))
    els.append(arrow(CX, D2_Y + D1_H, CX, ACCEPT_Y))
    els.append(branch_label(CX + 15, D2_Y + D1_H + 8, "Так"))

    els.append(rect(AX, ACCEPT_Y, AW, AH, STYLE["green_bg"]))
    els.append(label(AX, ACCEPT_Y, AW, AH,
                     "Додати в популяцію:\nстан кращий за початковий", size=16))

    # --- зворотний шлях: обидва відкидання повертають пошук у початок ---
    els.append(rect(RX, D2_Y + D1_H // 2 - RH // 2, RW, RH, GREY))
    els.append(label(RX, D2_Y + D1_H // 2 - RH // 2, RW, RH,
                     "Відкинути пошкоджений\nстан, спуск з початку", size=16))

    els.append(polyline([(LX, D1_Y + D1_H // 2), (LANE_OUTER, D1_Y + D1_H // 2),
                         (LANE_OUTER, BUS_Y), (LANE_BUS, BUS_Y)],
                        dashed=True, head="none"))
    els.append(polyline([(RX, D2_Y + D1_H // 2 + RH // 2), (RX, BUS_Y),
                         (LANE_BUS, BUS_Y)], dashed=True, head="none"))
    els.append(polyline([(LANE_BUS, BUS_Y), (LANE_BUS, T1_Y + T1_H // 2),
                         (MX, T1_Y + T1_H // 2)], dashed=True, head="end"))
    els.append(text(LANE_BUS + 20, 1000, 300,
                    "відкат: пошук ведеться\nіз початкового стану", size=16))

    # --- пояснення праворуч ---
    els.append(text(RX - 60, 300, 340,
                    "Що руйнується\nДо руйнування беруться до чотирьох серій,\n"
                    "пов'язаних спільним викладачем або групою:\n"
                    "саме вони конкурують за ті самі ресурси.",
                    size=16))
    els.append(text(RX - 60, 470, 340,
                    "Межа прийняття\nВтрата до 6000 балів допускається: стан\n"
                    "береться як сходинка, а не як результат.",
                    size=16))

    # --- умовні позначення та висновок ---
    els += base.legend(MX - 420, LEGEND_Y, CANVAS_W - (MX - 420), [
        (STYLE["green_bg"], "прийнятий стан:\nпотрапляє в популяцію", False),
        (STYLE["red_bg"], "зруйновано або\nперенесено", False),
        (GREY, "тимчасовий стан\nі перевірка умови", False),
        ("transparent", "зворотний шлях\n(пунктир)", True),
    ])
    els.append(text(MX - 420, NOTE_Y, CANVAS_W - (MX - 420),
                    "Зіпсований розклад ніколи не залишається результатом пошуку: він лише сходинка, з якої\n"
                    "пошук має піднятися вище, ніж був. Решта операцій шукають покращення монотонно і не\n"
                    "здатні перейти через штрафний хребет у ландшафті цільової функції.",
                    size=16))

    return base.new_doc(els)


if __name__ == "__main__":
    doc = build()
    path = base.save(doc, "destroy-repair.excalidraw")
    print(f"записано {path} ({len(doc['elements'])} елементів)\nперевірка:")
    base.validate(doc, containers=set(CONTAINERS))