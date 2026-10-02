#!/usr/bin/env python3
"""
Експорт рисунків Excalidraw у PNG для вставки в документ.

Навіщо це потрібно, якщо є SVG:

  1. Word 2016 і новіші вміє показувати SVG, але `pandoc` без `rsvg-convert`
     не створює растрову резервну копію — у файлі лишається порожній `<a:blip>`
     із самим SVG усередині. Старі версії Word, LibreOffice і Google Docs у
     такому разі показують порожнє місце. Для друку на комісії це неприйнятно.
  2. `qlmanage` (вбудований у macOS) малює SVG у квадратний холст і **обрізає**
     праву частину схеми, тому не придатний.

Розв'язок — headless Chrome: він шанує `viewBox` і дає точні розміри.

Шрифт. Схеми намальовані шрифтом Excalifont, якого в системі немає. Замість
нього ставиться `Times New Roman` — шрифт, який гарантовано є і який відповідає
оформленню решти документа. Через це метрики змінюються, тож кожен рисунок
потрібно переглянути очима: можливе переповнення тексту в блоці.

Запуск:
    python3 docs/thesis/figures/export-png.py
Результат:
    docs/thesis/figures/png/<name>.png
"""

import os
import re
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
OUT_DIR = os.path.join(HERE, "png")
CHROME = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"

# Excalifont -> Times New Roman. Порядок саме такий: у SVG шрифт задано стеком,
# і підстановка має замінити весь стек, інакше браузер усе одно не знайде
# Excalifont і піде у Comic Sans.
FONT_STACK = "'Excalifont','Comic Sans MS','Segoe Print',cursive"
FONT_TNR = "'Times New Roman',serif"

# Ширина полотна у CSS-пікеселях і множник щільності. 2 дає ~2x від найбільшої
# сторони, достатньо для друку на ~14 см.
SCALE = 2


def svg_to_png(svg_path, png_path):
    """Малює SVG через headless Chrome у PNG потрібного розміру."""
    svg = open(svg_path, encoding="utf-8").read()
    if FONT_STACK in svg:
        svg = svg.replace(FONT_STACK, FONT_TNR)
    # розміри з viewBox: Chrome потребує їх у самому документі
    m = re.search(r'viewBox="([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)"', svg)
    if not m:
        raise SystemExit(f"у {svg_path} немає viewBox — незрозуміло, який розмір полотна")
    _, _, w, h = (float(x) for x in m.groups())

    with tempfile.TemporaryDirectory() as tmp:
        # SVG із підставленим шрифтом, бо браузер не знає Excalifont
        svg_name = os.path.basename(svg_path)
        tmp_svg = os.path.join(tmp, svg_name)
        with open(tmp_svg, "w", encoding="utf-8") as fh:
            fh.write(svg)

        page = os.path.join(tmp, "page.html")
        with open(page, "w", encoding="utf-8") as fh:
            fh.write(
                "<!doctype html><meta charset='utf-8'>"
                "<style>html,body{margin:0;padding:0;background:#fff}</style>"
                f"<img src='file://{tmp_svg}' "
                f"style='width:{w}px;height:{h}px;display:block'>"
            )

        cmd = [
            CHROME, "--headless", "--disable-gpu", "--hide-scrollbars",
            f"--screenshot={png_path}",
            f"--window-size={int(w)},{int(h)}",
            f"--force-device-scale-factor={SCALE}",
            f"file://{page}",
        ]
        subprocess.run(cmd, check=True, capture_output=True)


def main():
    if not os.path.exists(CHROME):
        raise SystemExit(f"не знайдено Chrome: {CHROME}")
    os.makedirs(OUT_DIR, exist_ok=True)
    svgs = sorted(f for f in os.listdir(HERE) if f.endswith(".svg"))
    if not svgs:
        raise SystemExit("немає жодного SVG")
    for name in svgs:
        src = os.path.join(HERE, name)
        dst = os.path.join(OUT_DIR, name[:-4] + ".png")
        svg_to_png(src, dst)
        size = os.path.getsize(dst)
        print(f"  {name:26s} -> png/{name[:-4]}.png  {size // 1024} КБ")
    print(f"\nготово: {len(svgs)} рисунків у {OUT_DIR}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
