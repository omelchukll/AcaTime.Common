#!/usr/bin/env python3
"""
Дамп дисертації з .docx з індексами абзаців.

Pandoc створює авторитетний Markdown-baseline (він коректно переводить математику
OMML у LaTeX). Цей скрипт існує з двох інших причин:

  1. Стабільна адресація. У вихідному документі НЕМАє стилів заголовків Word,
     тож структура вгадується лише за жирним шрифтом і розміром. Індекси абзаців
     тут — єдиний спосіб однозначно вказати на «абзац 274» під час рев'ю.
  2. Виявлення втрат. Якщо індексу абзацу немає в Markdown-baseline, щось
     загубилося під час конвертації і це треба відновити вручну.

Математика виводиться як найкращий можливий звичайний текст (запуски m:t) — це
НЕ заміна LaTeX у виводі pandoc.

Використання:
    python3 extract-docx.py <шлях-к-docx> [-o out.txt]
"""

import argparse
import re
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile

W = "{http://schemas.openxmlformats.org/wordprocessingml/2006/main}"
M = "{http://schemas.openxmlformats.org/officeDocument/2006/math}"


def body_of(docx_path):
    with zipfile.ZipFile(docx_path) as z:
        with z.open("word/document.xml") as fh:
            return ET.parse(fh).getroot().find(W + "body")


def para_text(p):
    """Text of a paragraph, including math runs, tabs and breaks."""
    out = []
    for n in p.iter():
        if n.tag in (W + "t", M + "t"):
            out.append(n.text or "")
        elif n.tag == W + "tab":
            out.append("\t")
        elif n.tag == W + "br":
            out.append("\n")
    return "".join(out)


def para_format(p):
    """(max font half-points, any-bold, has-math, alignment)."""
    sizes, bold, = [], False
    for r in p.iter(W + "r"):
        rPr = r.find(W + "rPr")
        if rPr is None:
            continue
        sz = rPr.find(W + "sz")
        if sz is not None and sz.get(W + "val"):
            try:
                sizes.append(int(sz.get(W + "val")))
            except ValueError:
                pass
        if rPr.find(W + "b") is not None:
            bold = True
    jc = p.find(W + "pPr/" + W + "jc")
    align = jc.get(W + "val") if jc is not None else ""
    has_math = p.find(".//" + M + "oMath") is not None
    return (max(sizes) if sizes else 0, bold, has_math, align or "")


def clean(s):
    return re.sub(r"\s+", " ", s).strip()


def dump(body):
    idx = 0
    lines = []
    stats = {"paras": 0, "tables": 0, "math": 0, "empty": 0, "images": 0}

    for el in body:
        if el.tag not in (W + "p", W + "tbl"):
            continue
        idx += 1

        if el.tag == W + "tbl":
            rows = el.findall(W + "tr")
            ncols = len(rows[0].findall(W + "tc")) if rows else 0
            stats["tables"] += 1
            lines.append("")
            lines.append(f"[{idx:03d}] <<TABLE {len(rows)}x{ncols}>>")
            for r in rows:
                cells = [
                    clean(" ".join(para_text(p) for p in c.findall(W + "p")))
                    for c in r.findall(W + "tc")
                ]
                lines.append("        | " + " | ".join(cells))
            lines.append("")
            continue

        stats["paras"] += 1
        imgs = el.findall(".//" + W + "drawing") + el.findall(".//" + W + "pict")
        if imgs:
            stats["images"] += len(imgs)

        text = para_text(el)
        if not text.strip() and not imgs:
            stats["empty"] += 1

        mx, bold, has_math, align = para_format(el)
        if has_math:
            stats["math"] += 1

        # Structural inference: the doc has no heading styles, so guess from
        # formatting. >=28 half-points = 14pt+ which is body-text size here;
        # the real section titles are bold at 16pt (32 half-points).
        if bold and mx >= 28:
            kind = "TITLE"
        elif bold:
            kind = "bold"
        else:
            kind = "p"

        flags = f"{kind} sz={mx}"
        if has_math:
            flags += " +MATH"
        if align:
            flags += f" align={align}"

        body_txt = clean(text)
        if imgs and not body_txt:
            body_txt = f"<{len(imgs)} image(s)>"
        if not body_txt:
            body_txt = "<empty>"

        lines.append(f"[{idx:03d}] {{{flags}}} {body_txt}")

    return lines, stats


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("docx")
    ap.add_argument("-o", "--out", default="-")
    args = ap.parse_args()

    lines, stats = dump(body_of(args.docx))

    header = [
        "# Карта абзаців — дамп вихідного .docx",
        "#",
        "# Згенеровано docs/thesis/extract-docx.py. Не редагувати вручну.",
        "#",
        "# У вихідному документі НЕМАє стилів заголовків Word: структура вгадується",
        "# лише за жирним шрифтом і розміром. Індекси в дужках нижче — стабільна",
        "# адреса для рев'ю. KIND=TITLE — це припущення (жирний, >=14pt), не стиль.",
        "#",
        f"# абзаців={stats['paras']}  таблиць={stats['tables']}  "
        f"абзаців_з_математикою={stats['math']}  порожніх={stats['empty']}  "
        f"вбудованих_зображень={stats['images']}",
        "",
        "---",
        "",
    ]

    text = "\n".join(header + lines) + "\n"
    if args.out == "-":
        sys.stdout.write(text)
    else:
        with open(args.out, "w", encoding="utf-8") as fh:
            fh.write(text)
        print(f"записано {args.out}", file=sys.stderr)


if __name__ == "__main__":
    main()
