#!/usr/bin/env python3
"""
Спільна база для генераторів .excalidraw (рисунки розділу 2).

Навіщо окремий файл, а не копія коду в кожному генераторі:
  * STYLE береться з make-mutation-diagram.py — це єдине джерело кольорів
    і шрифту, тому нові схеми не можуть «від'їхати» від решти;
  * конструктори елементів гарантують ПОВНИЙ набір полів Excalidraw
    (id, seed, versionNonce, roundness, frameId тощо) — без них застосунок
    не відкриє файл;
  * validate() перевіряє файл програмно: унікальність id, обов'язкові поля,
    перетини прямокутників, «висячі» стрілки та розмір полотна.

Грабли, які вже з'ясовані (див. коментарі нижче):
  * у text() обов'язково передаємо bg="transparent" — інакше TypeError;
  * координати тримаємо кратними 10, щоб сітка читалася оком;
  * рядки з математикою не розриваємо подвійним пробілом.

Запуск (перевірка будь-якого файлу):
    python3 docs/thesis/figures/check-excalidraw.py figures/mutation.excalidraw
"""

import hashlib
import importlib.util
import json
import os
import re

HERE = os.path.dirname(os.path.abspath(__file__))

# --- STYLE з make-mutation-diagram.py --------------------------------------

def _load_style():
    """Читає STYLE з наявного генератора, щоб кольори не розходилися."""
    path = os.path.join(HERE, "make-mutation-diagram.py")
    spec = importlib.util.spec_from_file_location("make_mutation_diagram", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)          # безпечно: код за guard if __name__
    return module.STYLE


STYLE = _load_style()

GREY = "#e9ecef"          # рамки схем, індекси (те саме, що grey_bg у STYLE)
WHITE = "#ffffff"         # колір полотна: порожні комірки доменів

REQUIRED_FIELDS = (
    "id", "type", "x", "y", "width", "height", "angle", "strokeColor",
    "backgroundColor", "fillStyle", "strokeWidth", "strokeStyle", "roughness",
    "opacity", "groupIds", "frameId", "roundness", "seed", "version",
    "versionNonce", "isDeleted", "boundElements", "updated", "link", "locked",
)

# символи, за якими видно, що рядок математичний
_MATH_MARK = re.compile(r"[$^_\\]|σ|≤|≥")


# --- конструктори елементів ------------------------------------------------

def _digest(prefix, *parts):
    """16-символьний детермінований ідентифікатор елемента."""
    raw = "|".join(str(p) for p in parts)
    return hashlib.sha1(f"{prefix}|{raw}".encode()).hexdigest()[:16]


def _seed(*parts):
    """Детермінований seed.

    Excalidraw вимагає ненульового «випадкового» числа, але випадковість тут
    шкідлива: щоразу при перегенеруванні файлу diff показував би зміну всіх
    елементів, і в git немож було б побачити, що саме змінили в схемі. Тому
    seed виводиться з геометрії та порядку елементів: перезапуск без зміни
    коду не бруднить diff, а «живі» лінії Excalidraw лишаються різними для
    різних комірок.
    """
    return int(hashlib.sha1("|".join(str(p) for p in parts).encode())
               .hexdigest()[:7], 16) or 1


_INDEX = [0]


def reset_seeds():
    """Викликати на початку build(), щоб нумерація елементів була стабільною."""
    _INDEX[0] = 0


def _base(el_type, x, y, w, h, stroke=None, bg="transparent"):
    """Спільні поля елемента Excalidraw. Повний набір потрібен, щоб файл
    відкрився в застосунку, а не лише в бібліотеці."""
    _INDEX[0] += 1
    tag = _seed(el_type, x, y, w, h, _INDEX[0])
    return {
        "id": _digest("id", tag),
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
        "seed": _seed(el_type, x, y, w, h, _INDEX[0]),
        "version": 1,
        "versionNonce": _seed("nonce", _INDEX[0]),
        "isDeleted": False,
        "boundElements": None,
        "updated": 1,
        "link": None,
        "locked": False,
    }


def rect(x, y, w, h, bg=GREY, dashed=False, stroke=None, stroke_width=None,
         sharp=False):
    """Прямокутник. sharp=True — без закруглення: потрібно для планок, які
    мають читатися як планка, а не як «таблетка»."""
    el = _base("rectangle", x, y, w, h, stroke=stroke, bg=bg)
    if dashed:
        el["strokeStyle"] = "dashed"
    if stroke_width:
        el["strokeWidth"] = stroke_width
    if sharp:
        el["roundness"] = None
    return el


def ellipse(x, y, w, h, bg=GREY):
    el = _base("ellipse", x, y, w, h, bg=bg)
    el["roundness"] = None
    return el


def diamond(x, y, w, h, bg=GREY):
    """Рішення в блок-схемі (ромб), як у Visio-схемах доповіді."""
    el = _base("diamond", x, y, w, h, bg=bg)
    el["points"] = [[0, h / 2], [w / 2, 0], [w, h / 2], [w / 2, h]]
    return el


def _guard_math(s):
    """Формули не можна розривати подвійним пробілом — Excalidraw/PowerPoint
    ламає рядок, а ми б отримали формулу в два шматки. Наш код не переносить
    текст сам, але авторську помилку ловимо одразу."""
    if _MATH_MARK.search(s) and "  " in s:
        raise ValueError(f"рядок із математикою не можна ділити подвійним "
                         f"пробілом: {s!r}")


def text(x, y, w, s, size=16, align="left"):
    _guard_math(s)
    lines = s.split("\n")
    el = _base("text", x, y, w, int(size * 1.25) * len(lines), bg="transparent")
    el.update({
        "fontSize": size,
        "fontFamily": STYLE["font"],
        "text": s,
        "originalText": s,
        "textAlign": align,
        "verticalAlign": "top",
        "containerId": None,
        "autoResize": True,
        "lineHeight": 1.25,
    })
    return el


def label(x, y, w, h, s, size=18, align="center"):
    """Напис по центру прямокутника (x, y, w, h) — зручно для комірок
    доменів і блоків блок-схеми."""
    lines = s.split("\n")
    th = int(size * 1.25) * len(lines)
    return text(x, y + (h - th) // 2, w, s, size=size, align=align)


def arrow(x1, y1, x2, y2, dashed=False, head="end", stroke=None):
    return polyline([[x1, y1], [x2, y2]], dashed=dashed, head=head, stroke=stroke)


def polyline(pts, dashed=False, head="end", stroke=None):
    """Ламana з довільною кількістю точок. Перша точка — початок координат,
    наступні задаються абсолютно. Нормалізуємо до x,y = мінімум, щоб
    Excalidraw не заплутався з від'ємними зсувами."""
    xs = [p[0] for p in pts]
    ys = [p[1] for p in pts]
    minx, miny = min(xs), min(ys)
    local = [[p[0] - minx, p[1] - miny] for p in pts]
    el = _base("arrow", minx, miny, max(xs) - minx, max(ys) - miny, stroke=stroke)
    el.update({
        "points": local,
        "lastCommittedPoint": None,
        "startBinding": None,
        "endBinding": None,
        "startArrowhead": "arrow" if head in ("start", "both") else None,
        "endArrowhead": "arrow" if head in ("end", "both") else None,
        "elbowed": False,
        "strokeStyle": "dashed" if dashed else "solid",
    })
    return el


def abs_points(el):
    """Абсолютні координати стрілки (x, y + points)."""
    return [(el["x"] + p[0], el["y"] + p[1]) for p in el["points"]]


# --- сітка доменів ---------------------------------------------------------

class DomainGrid:
    """Сітка доменів хромосоми: рядки — пара, колонки — дата.

    Користувач задає лише заповнення (SPANS), розміри й підписи — рахуються
    самі, тому переїзд сітки в інше місце не ламає підписи.
    """

    def __init__(self, x, y, cols, rows, cell_w=110, cell_h=56, gap=8,
                 header_h=30, row_header_w=70, dates=None, pairs=None):
        self.x, self.y = x, y
        self.cols, self.rows = cols, rows
        self.cell_w, self.cell_h, self.gap = cell_w, cell_h, gap
        self.header_h, self.row_header_w = header_h, row_header_w
        self.dates = dates or [f"{i + 1:02d}.09" for i in range(cols)]
        self.pairs = pairs or [f"пара {i + 1}" for i in range(rows)]
        self.width = row_header_w + cols * cell_w + (cols - 1) * gap
        self.height = header_h + rows * cell_h + (rows - 1) * gap

    def box(self, row, col):
        """Лівий верхній кут комірки (row, col) та її розмір."""
        x = self.x + self.row_header_w + col * (self.cell_w + self.gap)
        y = self.y + self.header_h + row * (self.cell_h + self.gap)
        return x, y, self.cell_w, self.cell_h

    def center(self, row, col):
        x, y, w, h = self.box(row, col)
        return x + w // 2, y + h // 2

    def headers(self, size=14):
        els = []
        for col, d in enumerate(self.dates):
            x, y, w, h = self.box(0, col)
            els.append(label(x, self.y, w, self.header_h, d, size=size))
        for row, p in enumerate(self.pairs):
            els.append(label(self.x, self.y + self.header_h +
                             row * (self.cell_h + self.gap),
                             self.row_header_w, self.cell_h, p, size=14))
        return els

    def cells(self, spans, size=18, labels=None, emphasis=()):
        """Малює комірки за мапою (row, col) -> колір/стан.

        Смаки: 'healthy' (зелений), 'changed' (червоний), 'free' (вільний домен —
        без заливки, тобто колір полотна), 'hot' (сірий — проблемне місце,
        напис дає сам генератор), 'vacant' (звільнений домен: без заливки
        та з пунктиром), 'mark' (рамка без заливки).

        labels    — окремий словник із написом для конкретної комірки;
        emphasis — комірки, яким даємо жирший контур (акцент на одній серії).
        Обводити серію рамкою не варто: вона б заходила на сусідні комірки,
        а жирний контур читається одразу й нічого не перекриває.
        """
        labels = labels or {}
        fills = {"healthy": STYLE["green_bg"], "changed": STYLE["red_bg"],
                 "hot": GREY, "free": "transparent", "mark": "transparent",
                 "vacant": "transparent"}
        els = []
        for (row, col), kind in spans.items():
            x, y, w, h = self.box(row, col)
            if kind not in fills and kind != "vacant":
                raise ValueError(f"невідомий стан комірки: {kind}")
            els.append(rect(x, y, w, h, fills[kind],
                            dashed=(kind == "vacant"),
                            stroke_width=4 if (row, col) in emphasis else 2))
            if (row, col) in labels or kind_label(kind):
                els.append(label(x, y, w, h,
                                 labels.get((row, col), kind_label(kind)),
                                 size=size))
        return els


def kind_label(kind):
    """Напис за замовчуванням для комірки. Екскаліфонт не має «·» чи «—»,
    тому вільні та звільнені домени лишаються без напису: їх визначає
    заливка й пуптир рамки."""
    return {"healthy": "", "changed": "", "free": "", "vacant": ""}.get(kind, "")


# --- перевірка файлу -------------------------------------------------------

def _bbox(el):
    return (el["x"], el["y"], el["x"] + el["width"], el["y"] + el["height"])


def _overlap(a, b):
    ax0, ay0, ax1, ay1 = _bbox(a)
    bx0, by0, bx1, by1 = _bbox(b)
    dx = min(ax1, bx1) - max(ax0, bx0)
    dy = min(ay1, by1) - max(ay0, by0)
    return dx, dy


def _blocking(el):
    """Елемент, який «займає» місце: щось із заливкою, крім тексту."""
    return el["type"] in ("rectangle", "diamond", "ellipse") and \
        el.get("backgroundColor", "transparent") != "transparent"


def _border_distance(px, py, el):
    x0, y0, x1, y1 = _bbox(el)
    dx = max(x0 - px, 0, px - x1)
    dy = max(y0 - py, 0, py - y1)
    return (dx * dx + dy * dy) ** 0.5


def _inside(px, py, el, inset=4):
    x0, y0, x1, y1 = _bbox(el)
    return x0 + inset < px < x1 - inset and y0 + inset < py < y1 - inset


def _segment_distance(px, py, ax, ay, bx, by):
    """Відстань від точки до відрізка — щоб рахувати стики стрілок."""
    dx, dy = bx - ax, by - ay
    length = dx * dx + dy * dy
    t = 0.0 if length == 0 else max(0.0, min(1.0, ((px - ax) * dx + (py - ay) * dy)
                                             / length))
    return ((px - ax - t * dx) ** 2 + (py - ay - t * dy) ** 2) ** 0.5


def _text_approx_bbox(el):
    """Наближена геометрія напису: реальну ширину шрифту Excalidraw
    перераховує при відкритті, тож рахуємо з середньої ширини символу."""
    size = el.get("fontSize", 16)
    longest = max((len(line) for line in (el.get("text") or "").split("\n")),
                  default=0)
    w = max(20.0, longest * size * 0.52)
    if el.get("textAlign") == "center":
        x0 = el["x"] + el["width"] / 2 - w / 2
    elif el.get("textAlign") == "right":
        x0 = el["x"] + el["width"] - w
    else:
        x0 = el["x"]
    return (x0, el["y"], x0 + w, el["y"] + el["height"])


def infer_containers(els):
    """Рамки й обводки — елементи, «в які щось вміщено»:

      * незалитий прямокутник, усередині якого є інший елемент (рамка панелі,
        обводка серії);
      * прямокутник, що вміщує інший залий прямокутник — повністю або
        збігається з ним (блок блок-схеми з комірками-смугою всередині,
        синя смуга поверх зелених полів у схемі структур).

    Накладання, які не вкладаються один в одний (часткові), перевірка
    рахує помилкою: це вже схема, а не рамка.

    Такі елементи не «займають» місце, а отже не можуть бути причиною
    накладання, і є легітимними цілями для стрілок. Виводимо автоматично,
    щоб перевірка працювала і для файлів, згенерованих раніше.
    """
    ids = set()
    for el in els:
        if el["type"] != "rectangle":
            continue
        x0, y0, x1, y1 = _bbox(el)
        for other in els:
            if other["id"] == el["id"]:
                continue
            ox0, oy0, ox1, oy1 = _bbox(other)
            inside = x0 <= ox0 and oy0 <= oy1 and ox1 <= x1 and oy1 <= y1
            if not inside:
                continue
            if el.get("backgroundColor") == "transparent" or _blocking(other):
                ids.add(el["id"])
                break
    return ids


def validate(doc, containers=None, quiet=False):
    """Перевіряє документ і повертає підсумкові числа та список помилок.

    containers — множина id елементів-рамок; за замовчуванням виводиться
    з infer_containers().
    """
    els = doc["elements"]
    containers = infer_containers(els) if containers is None else containers
    errors, warnings = [], []

    # 1. унікальність id
    ids = [e["id"] for e in els]
    duplicates = {i for i in ids if ids.count(i) > 1}

    # 2. обов'язкові поля + стиль
    missing = [(e.get("id", "?"), f) for e in els for f in REQUIRED_FIELDS
               if f not in e]
    wrong_font = [e["id"] for e in els
                  if e["type"] == "text" and e.get("fontFamily") != STYLE["font"]]
    wrong_rough = [e["id"] for e in els if e.get("roughness") != STYLE["roughness"]]

    # 3. накладання прямокутників (рамки-контейнери ігноруємо)
    solids = [e for e in els if _blocking(e) and e["id"] not in containers]
    overlaps = []
    for i, a in enumerate(solids):
        for b in solids[i + 1:]:
            dx, dy = _overlap(a, b)
            if dx > 1 and dy > 1:
                overlaps.append((a["id"], b["id"], round(dx), round(dy)))

    # 4. накладання написів один на одного
    texts = [e for e in els if e["type"] == "text"]
    text_overlaps = []
    for i, a in enumerate(texts):
        ax0, ay0, ax1, ay1 = _text_approx_bbox(a)
        for b in texts[i + 1:]:
            bx0, by0, bx1, by1 = _text_approx_bbox(b)
            if min(ax1, bx1) - max(ax0, bx0) > 4 and min(ay1, by1) - max(ay0, by0) > 2:
                text_overlaps.append((a["id"], b["id"]))

    # 5. стрілки: кінці мають чіплятися фігури або іншої стрілки (стик),
    # а шлях — не різати ЗАЛИТІ фігури. Через рамку-контейнер проходити
    # можна: вона групує елементи, а не є об'єктом схеми.
    solids = [e for e in els if _blocking(e)]
    shapes = solids + [e for e in els if e["id"] in containers]
    arrows = [e for e in els if e["type"] == "arrow"]
    tol = 14.0
    dangling, crossing = [], []
    for ar in arrows:
        pts = abs_points(ar)
        others = [abs_points(o) for o in arrows if o["id"] != ar["id"]]
        for idx, (px, py) in ((0, pts[0]), (-1, pts[-1])):
            attached = bool(shapes) and min(_border_distance(px, py, s)
                                            for s in shapes) <= tol
            if not attached:      # стик з іншою стрілкою теж прив'язка
                attached = any(
                    _segment_distance(px, py, a[0], a[1], b[0], b[1]) <= tol
                    for line in others for a, b in zip(line, line[1:]))
            if not attached:
                dangling.append((ar["id"], idx, round(px), round(py)))
        for i in range(len(pts) - 1):
            (ax, ay), (bx, by) = pts[i], pts[i + 1]
            steps = max(2, int(max(abs(bx - ax), abs(by - ay)) // 10) + 1)
            for k in range(steps + 1):
                t = k / steps
                px, py = ax + (bx - ax) * t, ay + (by - ay) * t
                hit = next((s["id"] for s in solids if _inside(px, py, s)), None)
                if hit:
                    crossing.append((ar["id"], hit, round(px), round(py)))
                    break

    # 6. полотно
    xs = [e["x"] for e in els] + [e["x"] + e["width"] for e in els]
    ys = [e["y"] for e in els] + [e["y"] + e["height"] for e in els]
    w, h = (max(xs) - min(xs)) if xs else 0, (max(ys) - min(ys)) if ys else 0
    off_grid = [e["id"] for e in els
                if e["type"] == "rectangle" and (e["x"] % 10 or e["y"] % 10)]

    # 7. надто довгі рядки. Excalidraw не переносить напис сам, тож рядок
    #    довший за свою рамку просто виходить за полотно (у SVG видно одразу).
    long_lines = []
    for e in els:
        if e["type"] != "text":
            continue
        limit = e["width"] / (e.get("fontSize", 16) * 0.52)
        for line in (e.get("text") or "").split("\n"):
            if len(line) > limit:
                long_lines.append((e["id"], len(line), round(limit)))

    if duplicates:
        errors.append(f"дублікати id: {len(duplicates)}")
    if missing:
        errors.append(f"елементи без обов'язкових полів: {len(missing)}")
    if overlaps:
        errors.append(f"накладання прямокутників: {len(overlaps)}")
    if dangling:
        errors.append(f"стрілки без прив'язки: {len(dangling)}")
    if w < 600 or h < 400:
        errors.append(f"замале полотно: {w}x{h}")
    if wrong_font:
        errors.append(f"текст не Excalifont: {len(wrong_font)}")
    if wrong_rough:
        errors.append(f"інший roughness: {len(wrong_rough)}")
    for key, value in (("накладання написів", text_overlaps),
                       ("стрілки крізь фігури", crossing),
                       ("координати не кратні 10", off_grid),
                       ("рядки довші за рамку", long_lines)):
        if value:
            warnings.append(f"{key}: {len(value)}")

    by_type = {}
    for e in els:
        by_type[e["type"]] = by_type.get(e["type"], 0) + 1

    report = {
        "елементів": len(els),
        "за типами": by_type,
        "контейнерів (рамок)": len(containers),
        "накладань прямокутників": len(overlaps),
        "накладань написів": len(text_overlaps),
        "стрілок без прив'язки": len(dangling),
        "стрілок крізь фігури": len(crossing),
        "дублікатів id": len(duplicates),
        "елементів без полів": len(missing),
        "координат не кратні 10": len(off_grid),
        "рядків довших за рамку": len(long_lines),
        "полотно": f"{w:.0f}x{h:.0f} (відношення {w / h:.2f})",
        "помилки": errors,
        "попередження": warnings,
        "деталі помилок": (overlaps[:5] + dangling[:5] + crossing[:5]
                      + text_overlaps[:5] + long_lines[:5]),
    }

    if not quiet:
        for k, v in report.items():
            if k not in ("деталі помилок",):
                print(f"  {k}: {v}")
        for d in report["деталі помилок"]:
            print(f"    ! {d}")
        print("  ВЕРДИКТ:", "помилок немає" if not errors else "Є ПОМИЛКИ")
    return report


# --- збереження ------------------------------------------------------------

def legend(x, y, width, items, size=14, title="Позначення:"):
    """Умовні позначення: рядок зразків і підписів.

    items — перелік кортежів (колір, підпис, пунктир?). Ширина колонок
    ділиться між елементами, тож список можна доповнювати без переписування
    геометрії в генераторі.
    """
    els = []
    if title:
        els.append(text(x, y, 140, title, size=size + 1))
    x0 = x + 140
    step = ((width - 140) // len(items) // 10) * 10    # кратно 10 — щоб сітка читалася
    for i, item in enumerate(items):
        bg, caption = item[0], item[1]
        dashed = item[2] if len(item) > 2 else bg == "transparent"
        els.append(rect(x0 + i * step, y, 28, 28,
                        "transparent" if dashed else bg, dashed=dashed))
        els.append(text(x0 + i * step + 36, y - 4, step - 46, caption, size=size))
    return els


def save(doc, filename):
    out = os.path.join(HERE, filename)
    with open(out, "w", encoding="utf-8") as fh:
        json.dump(doc, fh, ensure_ascii=False, indent=2)
    return out


def new_doc(elements):
    return {
        "type": "excalidraw",
        "version": 2,
        "source": "https://excalidraw.com",
        "elements": elements,
        "appState": {"gridSize": None, "viewBackgroundColor": WHITE},
        "files": {},
    }