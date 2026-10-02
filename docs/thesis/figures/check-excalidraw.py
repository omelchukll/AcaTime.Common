#!/usr/bin/env python3
"""
Програмна перевірка файлу .excalidraw.

Перевіряє те, що око не бачить:
  * валідність JSON та унікальність усіх id;
  * наявність ПОВНОГО набору полів в кожному елементі (без них Excalidraw
    не відкриє файл);
  * чи не накладаються один на одного прямокутники з заливкою;
  * чи не накладаються написи один на одного;
  * чи не «висять» у повітрі стрілки (кінці мають чіплятися фігури)
    і чи не ріжуть вони інші фігури;
  * чи не порожнє полотно та чи адекватний його розмір;
  * чи всі написи Excalifont, а всі лінії roughness = 1;
  * чи координати прямокутників кратні 10.

Запуск:
    python3 docs/thesis/figures/check-excalidraw.py figures/mutation.excalidraw

Код повертає 1, якщо є помилки, — зручно для перевірки в CI.
"""

import json
import sys

import excalidraw_base as base


def main(argv):
    if len(argv) < 2:
        print(__doc__)
        return 2

    failed = False
    for path in argv[1:]:
        try:
            with open(path, encoding="utf-8") as fh:
                doc = json.load(fh)
        except (OSError, json.JSONDecodeError) as exc:
            print(f"{path}\n  НЕ ЧИТАЄТЬСЯ: {exc}")
            failed = True
            continue

        if doc.get("type") != "excalidraw" or "elements" not in doc:
            print(f"{path}\n  НЕ Є ДОКУМЕНТОМ EXCALIDRAW: ключі {sorted(doc)}")
            failed = True
            continue

        print(path)
        report = base.validate(doc)
        failed = failed or bool(report["помилки"])

    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))