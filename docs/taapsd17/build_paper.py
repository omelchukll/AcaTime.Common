#!/usr/bin/env python3
"""Build the TAAPSD 2026 two-page paper focused on the AcaTime GA.

Formatting follows the call for papers:
A4, 2.5 cm margins, Times New Roman 11 pt, single spacing,
1 cm paragraph indent, English abstract up to 10 lines.
"""

import re
from pathlib import Path

from docx import Document
from docx.enum.table import WD_TABLE_ALIGNMENT
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Cm, Pt

HERE = Path(__file__).parent
SOURCE = HERE / "paper.md"
OUT = HERE / "paper.docx"


def clean(text):
    return text.replace("`", "").strip()


def parse_source(path):
    lines = path.read_text(encoding="utf-8").splitlines()
    title = clean(lines[0].lstrip("#"))

    author_idx = next(
        i for i, line in enumerate(lines[1:], start=1)
        if line.strip().startswith("**")
    )
    author = clean(lines[author_idx].strip("*"))
    affiliation = clean(lines[author_idx + 1])
    address = clean(lines[author_idx + 2])
    email = clean(lines[author_idx + 3])

    body_start = next(
        i for i, line in enumerate(lines)
        if re.match(r"^\*\*[^*]+\.\*\*", line.strip())
    )
    abstract = " ".join(
        line.strip() for line in lines[author_idx + 4:body_start] if line.strip()
    )

    ref_start = next(
        i for i, line in enumerate(lines) if line.strip() == "**References**"
    )
    caption_idx = next(
        i for i, line in enumerate(lines) if line.strip().startswith("**Table 1.")
    )

    paragraphs = []
    current = []
    for line in lines[body_start:caption_idx]:
        stripped = line.strip()
        if not stripped:
            if current:
                paragraphs.append(" ".join(current))
                current = []
            continue
        if stripped.startswith("|") or stripped.startswith("**Table 1."):
            if current:
                paragraphs.append(" ".join(current))
                current = []
            continue
        current.append(stripped)
    if current:
        paragraphs.append(" ".join(current))

    body = []
    for para in paragraphs:
        match = re.match(r"^\*\*(.+?)\*\*\s*(.*)$", para, re.S)
        if not match:
            continue
        body.append((clean(match.group(1)), clean(match.group(2))))

    caption = clean(lines[caption_idx].replace("**Table 1.**", ""))

    table_lines = [line.strip() for line in lines if line.strip().startswith("|")]
    table_rows = []
    for line in table_lines:
        cells = [clean(cell) for cell in line.strip("|").split("|")]
        if all(re.fullmatch(r":?-{3,}:?", cell) for cell in cells):
            continue
        table_rows.append(cells)
    header = table_rows[0]
    rows = table_rows[1:]

    references = []
    current = []
    for line in lines[ref_start + 1:]:
        stripped = line.strip()
        if not stripped:
            if current:
                references.append(clean(" ".join(current)))
                current = []
            continue
        current.append(stripped)
    if current:
        references.append(clean(" ".join(current)))

    references = [
        re.sub(r"^\[\d+\]\s*", "", ref) for ref in references
    ]

    return {
        "title": title,
        "author": author,
        "affiliation": affiliation,
        "address": address,
        "email": email,
        "abstract": abstract,
        "body": body,
        "caption": caption,
        "table_header": header,
        "table_rows": rows,
        "references": references,
    }


content = parse_source(SOURCE)
TITLE = content["title"]
AUTHOR = content["author"]
AFFILIATION = content["affiliation"]
ADDRESS = content["address"]
EMAIL = content["email"]
ABSTRACT = content["abstract"]
BODY = content["body"]
TABLE_CAPTION = content["caption"]
TABLE_HEADER = content["table_header"]
TABLE_ROWS = content["table_rows"]
REFERENCES = content["references"]


def set_cell_margins(cell, top=30, start=60, bottom=30, end=60):
    """Set compact cell margins in twentieths of a point."""
    tc = cell._tc
    tc_pr = tc.get_or_add_tcPr()
    tc_mar = tc_pr.first_child_found_in("w:tcMar")
    if tc_mar is None:
        tc_mar = OxmlElement("w:tcMar")
        tc_pr.append(tc_mar)
    for tag, value in (("top", top), ("start", start), ("bottom", bottom), ("end", end)):
        node = tc_mar.find(qn(f"w:{tag}"))
        if node is None:
            node = OxmlElement(f"w:{tag}")
            tc_mar.append(node)
        node.set(qn("w:w"), str(value))
        node.set(qn("w:type"), "dxa")


def prevent_row_split(row):
    tr_pr = row._tr.get_or_add_trPr()
    tr_pr.append(OxmlElement("w:cantSplit"))


def add_run(paragraph, text, *, bold=False, italic=False):
    run = paragraph.add_run(text)
    run.bold = bold
    run.italic = italic
    run.font.name = "Times New Roman"
    run.font.size = Pt(11)
    run._element.rPr.rFonts.set(qn("w:eastAsia"), "Times New Roman")
    return run


def add_paragraph(
    doc,
    text="",
    *,
    bold=False,
    align=WD_ALIGN_PARAGRAPH.JUSTIFY,
    first_indent=None,
    keep_with_next=False,
    space_before=0,
    space_after=0,
):
    p = doc.add_paragraph()
    p.alignment = align
    pf = p.paragraph_format
    pf.space_before = Pt(space_before)
    pf.space_after = Pt(space_after)
    pf.line_spacing = 1.0
    if first_indent is not None:
        pf.first_line_indent = first_indent
    if keep_with_next:
        pf.keep_with_next = True
    if text:
        add_run(p, text, bold=bold)
    return p


def add_body_paragraph(doc, lead, text):
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.JUSTIFY
    pf = p.paragraph_format
    pf.space_before = Pt(0)
    pf.space_after = Pt(0)
    pf.line_spacing = 1.0
    pf.first_line_indent = Cm(1)
    add_run(p, lead + " ", bold=True)
    add_run(p, text)
    return p


doc = Document()

# Page setup: A4, 2.5 cm margins.
section = doc.sections[0]
section.page_width = Cm(21.0)
section.page_height = Cm(29.7)
section.top_margin = Cm(2.5)
section.bottom_margin = Cm(2.5)
section.left_margin = Cm(2.5)
section.right_margin = Cm(2.5)

# Normal style.
normal = doc.styles["Normal"]
normal.font.name = "Times New Roman"
normal.font.size = Pt(11)
normal.element.rPr.rFonts.set(qn("w:eastAsia"), "Times New Roman")
normal.paragraph_format.space_before = Pt(0)
normal.paragraph_format.space_after = Pt(0)
normal.paragraph_format.line_spacing = 1.0

# Title, authors, affiliation, address.
add_paragraph(doc, TITLE, bold=True, align=WD_ALIGN_PARAGRAPH.CENTER)
add_paragraph(doc, AUTHOR, align=WD_ALIGN_PARAGRAPH.CENTER)
add_paragraph(doc, AFFILIATION, align=WD_ALIGN_PARAGRAPH.CENTER)
add_paragraph(doc, ADDRESS, align=WD_ALIGN_PARAGRAPH.CENTER)
add_paragraph(doc, EMAIL, align=WD_ALIGN_PARAGRAPH.CENTER)

# Abstract: no first-line indent, justified.
add_paragraph(doc, ABSTRACT, align=WD_ALIGN_PARAGRAPH.JUSTIFY)

# Blank line after the abstract.
add_paragraph(doc, "", align=WD_ALIGN_PARAGRAPH.LEFT)

# Body with run-in bold headings.
for lead, text in BODY:
    add_body_paragraph(doc, lead, text)

# Table caption.
add_paragraph(doc, "", align=WD_ALIGN_PARAGRAPH.LEFT)
add_paragraph(doc, "", align=WD_ALIGN_PARAGRAPH.LEFT, keep_with_next=True)
caption_para = doc.paragraphs[-1]
add_run(caption_para, "Table 1. ", bold=True)
add_run(caption_para, TABLE_CAPTION)

# Table.
table = doc.add_table(rows=1, cols=3)
table.style = "Table Grid"
table.alignment = WD_TABLE_ALIGNMENT.CENTER
table.autofit = False
widths = [Cm(3.2), Cm(5.6), Cm(7.2)]
for cell, width in zip(table.rows[0].cells, widths):
    cell.width = width

header = table.rows[0]
for cell, text in zip(header.cells, TABLE_HEADER):
    cell.text = ""
    p = cell.paragraphs[0]
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    p.paragraph_format.space_before = Pt(0)
    p.paragraph_format.space_after = Pt(0)
    p.paragraph_format.line_spacing = 1.0
    add_run(p, text, bold=True)
    set_cell_margins(cell)
prevent_row_split(header)

for row_data in TABLE_ROWS:
    row = table.add_row()
    for cell, width in zip(row.cells, widths):
        cell.width = width
    for idx, (cell, text) in enumerate(zip(row.cells, row_data)):
        cell.text = ""
        p = cell.paragraphs[0]
        p.alignment = WD_ALIGN_PARAGRAPH.LEFT if idx == 0 else WD_ALIGN_PARAGRAPH.LEFT
        p.paragraph_format.space_before = Pt(0)
        p.paragraph_format.space_after = Pt(0)
        p.paragraph_format.line_spacing = 1.0
        add_run(p, text)
        set_cell_margins(cell)
    prevent_row_split(row)

# References.
add_paragraph(doc, "", align=WD_ALIGN_PARAGRAPH.LEFT)
add_paragraph(doc, "REFERENCES", bold=True, align=WD_ALIGN_PARAGRAPH.LEFT, keep_with_next=True)
for index, ref in enumerate(REFERENCES, start=1):
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.JUSTIFY
    pf = p.paragraph_format
    pf.space_before = Pt(0)
    pf.space_after = Pt(0)
    pf.line_spacing = 1.0
    pf.left_indent = Cm(0.8)
    pf.first_line_indent = Cm(-0.8)
    add_run(p, f"[{index}] {ref}")

# Document properties.
doc.core_properties.title = TITLE
doc.core_properties.author = "Daniil Miroshnykov"
doc.core_properties.subject = "TAAPSD 2026 conference paper"
doc.core_properties.keywords = (
    "university course timetabling; genetic algorithm; AcaTime; production "
    "scheduling; ITC 2019"
)

doc.save(OUT)
print(f"wrote {OUT}")
