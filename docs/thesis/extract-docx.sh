#!/usr/bin/env bash
#
# Re-extract the thesis baseline from the source .docx.
#
# Run from anywhere; paths are resolved relative to this script. Overwrites
# docs/thesis/baseline/ in place. The source .docx is never modified.
#
# Pipeline:
#   1. pandoc docx -> markdown. Chosen over `-t gfm` because gfm silently drops
#      inline images and mangles display math; the default markdown writer
#      preserves all 48 equations and all 18 images byte-for-byte.
#      Run with CWD=baseline and --extract-media=. so image refs stay relative
#      (./media/imageN.png) instead of being doubled into a nested path.
#   2. normalise-tables.py: pandoc emits Word tables as dashed "simple tables",
#      which need a pandoc extension to render and are painful to hand-edit.
#      Real tables become pipe tables; the 12 one-cell tables that merely wrap a
#      single HC*/SC* equation are unwrapped into standalone display math.
#   3. extract-docx.py: paragraph-indexed dump used to address parts of the
#      document in review (the source has no Word heading styles) and to detect
#      anything dropped by conversion.
#
# After changing the .docx, re-run this and diff the baseline to see what moved.

set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
docx="$repo/дослідж.docx"
out="$here/baseline"

[ -f "$docx" ] || { echo "source not found: $docx" >&2; exit 1; }
command -v pandoc >/dev/null || { echo "pandoc not installed (brew install pandoc)" >&2; exit 1; }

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
print(f"  equations      : {eq}")
print(f"  images         : {im}")
print(f"  pipe tables    : {tb}")
print(f"  TODO highlights: {td}")
PY

echo "baseline written to $out"
