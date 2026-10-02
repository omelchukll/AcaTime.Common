#!/usr/bin/env python3
"""
Збірка розділу 3 з окремих чернеток у один Markdown.

Працює так само, як assemble-chapter2.py: чернетки лежать у `drafts/` по одній на
підрозділ, службові коментарі `> ` прибираються під час збірки, а наприкінці
ставить контрольна сума на кількість підрозділів.

Відмінність від розділу 2 у порядку: спочатку йдуть підрозділи 3.1-3.6, а
висновки 3.7 — останніми. Підсумки всередині підрозділів навмисно не
налаштовані: за аналогією до першого розділу роботи воно ставляться один раз на
розділ.

Запуск:
    python3 docs/thesis/assemble-chapter3.py
"""

import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
DRAFTS = os.path.join(HERE, "drafts")
OUT = os.path.join(HERE, "rozdil-3.md")

ORDER = [
    ("3.1-arhitektura.md", "3.1 Архітектура програмної реалізації"),
    ("3.2-delta-ocinka.md", "3.2 Дельта-оцінка як основний внесок реалізації"),
    ("3.3-tochnist.md", "3.3 Точність оцінювання"),
    ("3.4-klonuvannya.md", "3.4 Клонування стану та витрати пам'яті"),
    ("3.5-paralelizm.md", "3.5 Паралелізм"),
    ("3.6-instrumentuvannya.md", "3.6 Інструментування"),
    ("3.7-vysnovky.md", "3.7 Висновки до розділу 3"),
]

EXPECTED = len(ORDER)


def clean(text):
    """
    Прибирає службові коментарі та надлишкові порожні рядки.

    Окремо видаляється перший рядок чернетки — це службовий заголовок виду
    «# Чернетка §3.1 — на погляд автору», який інакше потрапив би у документ
    як підрозділ. Справжній заголовок підрозділу починається з «## », тому
    перевіряється саме цей префікс, а не перший рядок взагалі.
    """
    lines = text.split("\n")
    # службовий заголовок: рядок рівня «#», не «##»
    while lines and not lines[0].strip():
        lines.pop(0)
    if lines and lines[0].startswith("# ") and not lines[0].startswith("## "):
        lines.pop(0)
    out = [ln for ln in lines if not ln.lstrip().startswith(">")]
    text = "\n".join(out)
    text = re.sub(r"\n{3,}", "\n\n", text)
    return text.strip() + "\n"


def main():
    parts = []
    missing = []
    for filename, heading in ORDER:
        path = os.path.join(DRAFTS, filename)
        if not os.path.exists(path):
            missing.append(filename)
            continue
        body = clean(open(path, encoding="utf-8").read())
        # заголовок беремо з файлу, щоб не розходитися з чернеткою
        m = re.search(r"^##\s+(.+)$", body, re.M)
        actual = m.group(1).strip() if m else heading
        parts.append((actual, body))

    if missing:
        print("відсутні чернетки:", ", ".join(missing), file=sys.stderr)
        return 1

    if len(parts) != EXPECTED:
        print("підрозділів: %d, очікувалося %d" % (len(parts), EXPECTED),
              file=sys.stderr)
        return 1

    intro = (
        "# Розділ 3. Програмна реалізація запропонованого методу\n\n"
        "Розділ 2 описує запропонований метод формування навчального розкладу.\n"
        "У цьому розділі розглядається його програмна реалізація, а також\n"
        "досліджуються шляхи підвищення її ефективності, оскільки саме\n"
        "продуктивність визначає, скільки варіантів розкладу алгоритм встигає\n"
        "перебрати за відведений час.\n\n"
    )

    with open(OUT, "w", encoding="utf-8") as fh:
        fh.write(intro)
        for i, (heading, body) in enumerate(parts):
            fh.write(body if i == 0 else body)
            fh.write("\n")

    words = sum(len(b.split()) for _, b in parts)
    print("записано %s" % OUT)
    print("підрозділів: %d, слів: %d" % (len(parts), words))
    for heading, _ in parts:
        print("  " + heading)
    return 0


if __name__ == "__main__":
    sys.exit(main())
