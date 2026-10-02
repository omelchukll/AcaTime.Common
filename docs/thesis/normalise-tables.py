#!/usr/bin/env python3
"""
Normalise pandoc's "simple tables" into pipe tables.

Pandoc's Markdown writer emits Word-sourced tables in the dashed "simple table"
format regardless of --to/--from flags. That form is legal pandoc Markdown but:

  * it needs the `simple_tables` extension to render (plain GitHub shows
    literal dashes),
  * it is fiddly to hand-edit -- column widths are encoded in dash runs, so
    inserting a row means recomputing every dash count.

Pipe tables are trivially editable and render everywhere, which matters because
chapters 3 and 4 add a lot of result/ablation tables.

The parse mirrors pandoc's own simple-table reader: a cell boundary is 2+ spaces,
so this is symmetric with the writer that produced the input.

Usage:
    python3 normalise-tables.py <in.md> [-o out.md]
    (in-place when -o is omitted)
"""

import argparse
import re
import sys

DASH = re.compile(r"^\s{2,}-[- ]*$")
SPLIT = re.compile(r"\s{2,}")


def is_dash(line):
    return bool(DASH.match(line))


def to_cells(line):
    if "$" in line:
        # Never split a line holding LaTeX: `\ ` (escaped space) and `\;`
        # would be torn apart and rejoined with a pipe, corrupting the maths.
        return [line.strip()]
    return [c.strip() for c in SPLIT.split(line.strip()) if c.strip() != ""]


def is_math_block(block):
    """True if this 'table' is really Word wrapping a lone equation.

    Word stores the HC*/SC* constraints as 1x1 tables whose only cell holds an
    equation. Those are layout artifacts, not tabular data: emitting them as
    pipe tables invents a meaningless header row and risks mangling the maths,
    so they are unwrapped into standalone display equations instead.
    """
    return any("$" in ln for ln in block)


def unwrap_math(block):
    """Emit the contents of a 1x1 math-wrapper table as plain blocks."""
    out = []
    for ln in block:
        if is_dash(ln) or not ln.strip():
            continue
        out.append(ln.strip())
    return out


def fix_table(block):
    """block: list[str] of raw lines forming one simple table."""
    # Locate the two structural dashed lines: the one above the header and the
    # one below it. Everything between = header, after = body.
    dash_idx = [i for i, ln in enumerate(block) if is_dash(ln)]
    if len(dash_idx) < 2:
        return None

    head_start, head_end = dash_idx[0], dash_idx[1]
    header_lines = block[head_start + 1 : head_end]
    body_lines = block[head_end + 1 :]

    # Trailing closing rule is not a content line.
    body_lines = [ln for ln in body_lines if not is_dash(ln)]

    header = []
    for ln in header_lines:
        header.extend(to_cells(ln))
    if not header:
        return None

    ncols = len(header)
    rows = []
    for ln in body_lines:
        if not ln.strip():
            continue
        cells = to_cells(ln)
        # Pad/rtrim so every row matches the header width.
        cells = (cells + [""] * ncols)[:ncols]
        rows.append(cells)

    def esc(c):
        return c.replace("|", "\\|")

    out = ["| " + " | ".join(esc(c) for c in header) + " |"]
    out.append("|" + "|".join([" --- "] * ncols) + "|")
    for r in rows:
        out.append("| " + " | ".join(esc(c) for c in r) + " |")
    return out


def normalise(text):
    lines = text.split("\n")
    out, i, converted = [], 0, 0

    while i < len(lines):
        if is_dash(lines[i]):
            # Gather the maximal run of table lines: dash rules and indented
            # content, tolerating the blank lines pandoc puts between rows.
            j, block = i, []
            while j < len(lines):
                ln = lines[j]
                if is_dash(ln) or (ln[:2] == "  " and ln.strip()):
                    block.append(ln)
                    j += 1
                elif not ln.strip() and j + 1 < len(lines) \
                        and (is_dash(lines[j + 1]) or (lines[j + 1][:2] == "  " and lines[j + 1].strip())):
                    block.append("")
                    j += 1
                else:
                    break

            if is_math_block(block):
                out.extend(unwrap_math(block))
                converted += 1
                out.append("")
                i = j
                continue

            fixed = fix_table(block)
            if fixed:
                out.extend(fixed)
                converted += 1
                out.append("")
                i = j
                continue
        out.append(lines[i])
        i += 1

    return "\n".join(out), converted


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("path")
    ap.add_argument("-o", "--out")
    args = ap.parse_args()

    with open(args.path, encoding="utf-8") as fh:
        text = fh.read()

    new, n = normalise(text)

    if args.out:
        with open(args.out, "w", encoding="utf-8") as fh:
            fh.write(new)
    else:
        with open(args.path, "w", encoding="utf-8") as fh:
            fh.write(new)

    print(f"converted {n} simple table(s) -> pipe tables", file=sys.stderr)


if __name__ == "__main__":
    main()
