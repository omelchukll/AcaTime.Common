#!/usr/bin/env bash
#
# Повторна витягка baseline дисертації з вихідного .docx.
#
# Запускається з будь-якого каталогу; шляги визначаються відносно цього файлу.
# Перезаписує docs/thesis/baseline/. Вихідний .docx не змінюється ніколи.
#
# Конвеєр:
#   1. pandoc docx -> markdown. Обрано замість `-t gfm`, бо gfm непомітно
#      втрачає вбудовані зображення та псує формули з окремим рядком; звичайний
#      markdown-вивід зберігає всі 48 формул і всі 18 зображень побайтово.
#      Запуск із CWD=baseline та --extract-media=. — тоді посилання на зображення
#      лишаються відносними (./media/imageN.png), а не дублюються в nested-шлях.
#   2. normalise-tables.py: pandoc віддає таблиці Word у вигляді «простих
#      таблиць» із пунктирними лініями, які потребують розширення pandoc для
#      відображення й незручні для ручного редагування. Справжні таблиці стають
#      pipe-таблицями; 12 таблиць в одну комірку, які лише тримають одну формулу
#      HC*/SC*, розпаковуються в окремі вирази.
#   3. extract-docx.py: дамп з індексами абзаців — для адресації частин
#      документу під час рев'ю (у джерелі немає стилів заголовків Word) і для
#      виявлення втрат під час конвертації.
#
# Після зміни .docx перезапустіть це і подивіться diff, щоб побачити, що рухнуло.

set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
docx="$repo/дослідж.docx"
out="$here/baseline"

[ -f "$docx" ] || { echo "джерело не знайдено: $docx" >&2; exit 1; }
command -v pandoc >/dev/null || { echo "pandoc не встановлено (brew install pandoc)" >&2; exit 1; }

mkdir -p "$out"
rm -rf "$out/media"

# 1. convert
( cd "$out" && pandoc -f docx -t markdown --wrap=none --extract-media=. \
    -o "$(basename "$docx" .docx).md" "$docx" )

# 2. normalise tables
python3 "$here/normalise-tables.py" "$out/$(basename "$docx" .docx).md"

# 3. paragraph map (safety net / stable addressing)
python3 "$here/extract-docx.py" "$docx" -o "$out/paragraph-map.txt"

# 4. report inventory
python3 - "$out/$(basename "$docx" .docx).md" <<'PY'
import re, sys
md = open(sys.argv[1], encoding="utf-8").read()
eq = len(re.findall(r"\$\$.+?\$\$|(?<!\$)\$[^$\n]+\$(?!\$)", md, re.S))
im = len(re.findall(r"!\[[^\]]*\]\([^)]*\)", md))
tb = len(re.findall(r"^\|[\s:|-]+\|$", md, re.M))
td = len(re.findall(r"\[[^\]]*\]\{\.mark\}", md))
print(f"  формул         : {eq}")
print(f"  зображень      : {im}")
print(f"  pipe-таблиць   : {tb}")
print(f"  TODO-підсвіток : {td}")
PY

echo "baseline записано у $out"
