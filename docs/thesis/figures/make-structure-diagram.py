#!/usr/bin/env python3
"""
Генератор схеми структур даних хромосоми (.excalidraw) — рис. 2.1.

Закриває ноту в чернетці: «(можливо варто додати UML діаграми для запропонованих
структур даних)».

Усі поля звірено з кодом:
  ScheduleSlotDTO — AcaTime.ScheduleCommon/Models/Calc/ScheduleSlotDTO.cs
  SlotTracker     — Acatime.Algorithm.Genetic/Models/SlotTracker.cs
  DomainValue     — Acatime.Algorithm.Genetic/Models/DomainValue.cs

Запуск:
    python3 docs/thesis/figures/make-structure-diagram.py
"""

import json
import os
import random
import uuid

STYLE = {
    "green_bg": "#b2f2bb",
    "blue_bg": "#a5d8ff",
    "red_bg": "#ffc9c9",
    "grey_bg": "#e9ecef",
    "stroke": "#1e1e1e",
    "font": 5,            # Excalifont
    "roughness": 1,
}

BOX_W, HDR_H, ROW_H = 330, 46, 30
GAP = 40


def _seed():
    return random.randint(1, 2 ** 31 - 1)


def _base(t, x, y, w, h, bg="transparent"):
    return {
        "id": uuid.uuid4().hex[:16], "type": t,
        "x": x, "y": y, "width": w, "height": h, "angle": 0,
        "strokeColor": STYLE["stroke"], "backgroundColor": bg,
        "fillStyle": "solid", "strokeWidth": 2, "strokeStyle": "solid",
        "roughness": STYLE["roughness"], "opacity": 100,
        "groupIds": [], "frameId": None,
        "roundness": {"type": 3} if t == "rectangle" else None,
        "seed": _seed(), "version": 1, "versionNonce": _seed(),
        "isDeleted": False, "boundElements": None, "updated": 1,
        "link": None, "locked": False,
    }


def text(x, y, w, s, size=16, align="left"):
    el = _base("text", x, y, w, int(size * 1.25) * len(s.split("\n")), "transparent")
    el.update({"fontSize": size, "fontFamily": STYLE["font"], "text": s,
               "originalText": s, "textAlign": align, "verticalAlign": "top",
               "containerId": None, "autoResize": True, "lineHeight": 1.25})
    return el


def arrow(x1, y1, x2, y2, dashed=False):
    el = _base("arrow", x1, y1, x2 - x1, y2 - y1)
    el.update({"points": [[0, 0], [x2 - x1, y2 - y1]],
               "lastCommittedPoint": None, "startBinding": None,
               "endBinding": None, "startArrowhead": None,
               "endArrowhead": "arrow", "elbowed": False,
               "strokeStyle": "dashed" if dashed else "solid"})
    return el


def uml_box(x, y, name, fields, bg, header=True):
    """Прямокутник у нотації UML: назва + поля. Повертає (елементи, низ)."""
    els, cy = [], y
    if header:
        els.append(_base("rectangle", x, y, BOX_W, HDR_H, STYLE["grey_bg"]))
        els.append(text(x + 14, y + 13, BOX_W - 28, name, size=19))
        cy += HDR_H
    for f in fields:
        els.append(_base("rectangle", x, cy, BOX_W, ROW_H, bg))
        els.append(text(x + 14, cy + 7, BOX_W - 28, f, size=15))
        cy += ROW_H
    els.append(_base("rectangle", x, y, BOX_W, cy - y, "transparent"))
    return els, cy


def build():
    els = [text(60, 30, 1300, "Рис. 2.1 — Структури даних хромосоми", size=26)]

    # --- Ліворуч: ScheduleSlotDTO (ген) ---
    slot_fields = [
        "Id: long",
        "LessonNumber: int",
        "Date: DateTime",
        "PairNumber: int",
        "GroupSubject: GroupSubjectDTO",
        "Classroom: ClassroomDTO?",
        "LessonSeriesId: int?",
        "LessonSeriesLength: int",
    ]
    e, slot_bottom = uml_box(60, 110, "ScheduleSlotDTO — «Заняття»", slot_fields,
                             STYLE["green_bg"])
    els += e

    # серія підкреслена окремим кольором
    for i in (6, 7):
        els.append(_base("rectangle", 60, 110 + HDR_H + i * ROW_H, BOX_W, ROW_H,
                         STYLE["blue_bg"]))
    els.append(text(60 + BOX_W + 14, 110 + HDR_H + 6 * ROW_H + 6, 220,
                    "← поля серії", size=15))

    # --- Праворуч: SlotTracker ---
    tr_fields = [
        "ScheduleSlot: ScheduleSlotDTO",
        "SeriesId: int?",
        "SeriesLength: int",
        "IsFirstTrackerInSeries: bool",
        "IsLowDaysDanger: bool",
        "WeekShift: int",
        "AvailableDomains: SortedSet<DomainValue>",
        "RejectedDomains: Dictionary<int, List<DomainValue>>",
        "IsAssigned: bool",
        "AssignStep: int",
    ]
    e, _ = uml_box(560, 110, "SlotTracker — «Трекер»", tr_fields, STYLE["red_bg"])
    els += e

    # --- DomainValue під трекером ---
    e, _ = uml_box(560, 110 + HDR_H + 10 * ROW_H + 60, "DomainValue",
                   ["Date: DateTime", "PairNumber: int"], STYLE["blue_bg"])
    els += e

    # --- зв'язки ---
    els.append(arrow(60 + BOX_W, 110 + HDR_H // 2, 560, 110 + HDR_H // 2))
    els.append(text(60 + BOX_W + 20, 110 + HDR_H // 2 - 46, 150,
                    "містить\n(1 : 1)", size=15))

    els.append(text(560, 110 + HDR_H + 10 * ROW_H + 20, 330,
                    "ключ словника: значення", size=15))
    els.append(arrow(560 + 165, 110 + HDR_H + 10 * ROW_H + 50,
                     560 + 165, 110 + HDR_H + 10 * ROW_H + 58))

    # --- індекси праворуч від всього ---
    idx_x = 980
    idx = [
        "Індекси (п посилання на гени):",
        "teacherSlots[викладач] → список",
        "groupsSlots[група] → список",
        "FirstTrackers — перші в серіях",
        "assignedBy[викладач][дата]",
        "assignedBy[група][дата]",
        "assignedClassrooms[дата][пар][авд.]",
    ]
    e, _ = uml_box(idx_x, 110, "", idx, STYLE["grey_bg"], header=False)
    els += e

    els.append(text(60, slot_bottom + 40, 1300,
                    "Хромосома — це словник «Заняття» → «Трекер»; решта структур "
                    "не копіюють гени, а лише посилаються на них.", size=17))

    return {"type": "excalidraw", "version": 2,
            "source": "https://excalidraw.com", "elements": els,
            "appState": {"gridSize": None, "viewBackgroundColor": "#ffffff"},
            "files": {}}


if __name__ == "__main__":
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                       "structure.excalidraw")
    doc = build()
    with open(out, "w", encoding="utf-8") as fh:
        json.dump(doc, fh, ensure_ascii=False, indent=2)
    print(f"записано {out} ({len(doc['elements'])} елементів)")
