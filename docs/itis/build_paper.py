#!/usr/bin/env python3
"""Build the IT&I(s) 2026 short-paper DOCX from paper-itis.md.

The Markdown file is the source of truth. The script preserves the author's
wording exactly; it only removes Markdown backticks and maps the structure to
the IT&I(s) template layout (A4, 2 cm margins, Times New Roman 14 pt body,
12 pt references, no abstract).
"""

import re
from pathlib import Path

from docx import Document
from docx.enum.table import WD_TABLE_ALIGNMENT
from docx.enum.text import WD_ALIGN_PARAGRAPH, WD_TAB_ALIGNMENT
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Cm, Pt

HERE = Path(__file__).parent
SOURCE = HERE / "paper-itis.md"
OUT = HERE / "paper-itis.docx"


def clean(text):
    return text.replace("`", "").strip()


def parse_source(path):
    lines = path.read_text(encoding="utf-8").splitlines()
    title = clean(lines[0].lstrip("#"))

    nonempty = [line for line in lines[1:] if line.strip()]
    author = clean(nonempty[0].strip("*"))
    position = clean(nonempty[1])
    university = clean(nonempty[2])
    email = ""
    if len(nonempty) > 3 and nonempty[3].strip().lower().startswith("e-mail:"):
        email = clean(nonempty[3])

    ref_start = next(
        i for i, line in enumerate(lines) if line.strip() == "**References**"
    )
    body_start = next(
        i for i, line in enumerate(lines)
        if re.match(r"^\*\*[^*]+\.\*\*", line.strip())
    )
    caption_idx = next(
        i for i, line in enumerate(lines) if line.strip().startswith("**Table 1.")
    )
    table_indices = [i for i, line in enumerate(lines) if line.strip().startswith("|")]
    table_start = min(table_indices)
    table_end = max(table_indices)

    def collect_paragraphs(start, end):
        collected = []
        current = []
        for line in lines[start:end]:
            stripped = line.strip()
            if not stripped:
                if current:
                    collected.append(" ".join(current))
                    current = []
                continue
            if stripped.startswith("|") or stripped.startswith("**Table 1."):
                if current:
                    collected.append(" ".join(current))
                    current = []
                continue
            current.append(stripped)
        if current:
            collected.append(" ".join(current))
        return collected

    def to_body(paragraphs):
        body = []
        for para in paragraphs:
            match = re.match(r"^\*\*(.+?)\*\*\s*(.*)$", para, re.S)
            if not match:
                continue
            body.append((clean(match.group(1)), clean(match.group(2))))
        return body

    body_before = to_body(collect_paragraphs(body_start, caption_idx))
    body_after = to_body(collect_paragraphs(table_end + 1, ref_start))

    caption = ""
    for line in lines:
        if line.strip().startswith("**Table 1."):
            caption = clean(line.replace("**Table 1.**", ""))
            break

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
        if line.strip():
            current.append(line.strip())
        elif current:
            references.append(clean(" ".join(current)))
            current = []
    if current:
        references.append(clean(" ".join(current)))

    return {
        "title": title,
        "author": author,
        "position": position,
        "university": university,
        "email": email,
        "body_before": body_before,
        "body_after": body_after,
        "caption": caption,
        "table_header": header,
        "table_rows": rows,
        "references": references,
    }


def set_cell_margins(cell, top=30, start=70, bottom=30, end=70):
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


def add_run(paragraph, text, *, bold=False, italic=False, size=14):
    run = paragraph.add_run(text)
    run.bold = bold
    run.italic = italic
    run.font.name = "Times New Roman"
    run.font.size = Pt(size)
    run._element.rPr.rFonts.set(qn("w:eastAsia"), "Times New Roman")
    return run


def add_body_paragraph(doc, lead, text):
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.JUSTIFY
    pf = p.paragraph_format
    pf.space_before = Pt(0)
    pf.space_after = Pt(0)
    pf.line_spacing = 1.0
    pf.first_line_indent = Cm(1.0)
    add_run(p, lead + " ", bold=True, size=14)
    if text:
        add_run(p, text, size=14)
    return p


def add_markdown_runs(paragraph, text, *, size=12):
    """Render simple *italic* spans without changing any other characters."""
    parts = re.split(r"(\*[^*]+\*)", text)
    for part in parts:
        if not part:
            continue
        if part.startswith("*") and part.endswith("*") and len(part) > 2:
            add_run(paragraph, part[1:-1], italic=True, size=size)
        else:
            add_run(paragraph, part, size=size)


def add_page_field(paragraph, size=12):
    run = paragraph.add_run()
    fld_begin = OxmlElement("w:fldChar")
    fld_begin.set(qn("w:fldCharType"), "begin")
    instr = OxmlElement("w:instrText")
    instr.set(qn("xml:space"), "preserve")
    instr.text = " PAGE "
    fld_end = OxmlElement("w:fldChar")
    fld_end.set(qn("w:fldCharType"), "end")
    run._r.append(fld_begin)
    run._r.append(instr)
    run._r.append(fld_end)
    run.font.name = "Times New Roman"
    run.font.size = Pt(size)


def main():
    content = parse_source(SOURCE)

    doc = Document()
    section = doc.sections[0]
    section.page_width = Cm(21.0)
    section.page_height = Cm(29.7)
    section.top_margin = Cm(2.0)
    section.bottom_margin = Cm(2.0)
    section.left_margin = Cm(2.0)
    section.right_margin = Cm(2.0)
    section.header_distance = Cm(1.0)
    section.footer_distance = Cm(1.0)

    normal = doc.styles["Normal"]
    normal.font.name = "Times New Roman"
    normal.font.size = Pt(14)
    normal.element.rPr.rFonts.set(qn("w:eastAsia"), "Times New Roman")
    normal.paragraph_format.space_before = Pt(0)
    normal.paragraph_format.space_after = Pt(0)
    normal.paragraph_format.line_spacing = 1.0

    header = section.header
    hp = header.paragraphs[0]
    hp.alignment = WD_ALIGN_PARAGRAPH.LEFT
    hp.paragraph_format.tab_stops.add_tab_stop(Cm(8.5), WD_TAB_ALIGNMENT.CENTER)
    hp.paragraph_format.tab_stops.add_tab_stop(Cm(17.0), WD_TAB_ALIGNMENT.RIGHT)
    add_run(hp, "\tInformation Technology and Implementation (IT&Is-2026)\t", size=12)
    add_page_field(hp, size=14)

    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.LEFT
    add_run(p, content["author"], bold=True, italic=True, size=14)
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.LEFT
    add_run(p, content["position"], size=14)
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.LEFT
    add_run(p, content["university"], italic=True, size=14)
    if content["email"]:
        p = doc.add_paragraph()
        p.alignment = WD_ALIGN_PARAGRAPH.LEFT
        add_run(p, content["email"], size=12)

    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    p.paragraph_format.space_before = Pt(12)
    p.paragraph_format.space_after = Pt(12)
    add_run(p, content["title"], bold=True, size=14)

    for lead, text in content["body_before"]:
        add_body_paragraph(doc, lead, text)

    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.LEFT
    p.paragraph_format.space_before = Pt(8)
    p.paragraph_format.space_after = Pt(3)
    p.paragraph_format.keep_with_next = True
    add_run(p, "Table 1. ", bold=True, size=12)
    add_run(p, content["caption"], size=12)

    table = doc.add_table(rows=1, cols=4)
    table.style = "Table Grid"
    table.alignment = WD_TABLE_ALIGNMENT.CENTER
    table.autofit = False
    widths = [Cm(2.9), Cm(5.6), Cm(4.4), Cm(3.5)]
    for cell, width in zip(table.rows[0].cells, widths):
        cell.width = width

    header_row = table.rows[0]
    for cell, text in zip(header_row.cells, content["table_header"]):
        cell.text = ""
        p = cell.paragraphs[0]
        p.alignment = WD_ALIGN_PARAGRAPH.CENTER
        p.paragraph_format.space_before = Pt(0)
        p.paragraph_format.space_after = Pt(0)
        add_run(p, text, bold=True, size=11)
        set_cell_margins(cell)
    prevent_row_split(header_row)

    for row_data in content["table_rows"]:
        row = table.add_row()
        for cell, width in zip(row.cells, widths):
            cell.width = width
        for idx, (cell, text) in enumerate(zip(row.cells, row_data)):
            cell.text = ""
            p = cell.paragraphs[0]
            p.alignment = WD_ALIGN_PARAGRAPH.LEFT if idx in (0, 1, 2) else WD_ALIGN_PARAGRAPH.CENTER
            p.paragraph_format.space_before = Pt(0)
            p.paragraph_format.space_after = Pt(0)
            add_run(p, text, size=11)
            set_cell_margins(cell)
        prevent_row_split(row)

    for idx, (lead, text) in enumerate(content["body_after"]):
        if lead.lower().startswith("data/code"):
            p = doc.add_paragraph()
            p.alignment = WD_ALIGN_PARAGRAPH.LEFT
            pf = p.paragraph_format
            pf.space_before = Pt(4)
            pf.space_after = Pt(0)
            pf.line_spacing = 1.0
            add_run(p, "Data/code: ", bold=True, size=10)
            add_run(p, text, size=10)
        else:
            p = add_body_paragraph(doc, lead, text)

    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.LEFT
    p.paragraph_format.space_before = Pt(10)
    p.paragraph_format.space_after = Pt(2)
    p.paragraph_format.keep_with_next = True
    add_run(p, "References:", bold=True, size=12)

    for idx, ref in enumerate(content["references"], start=1):
        ref_text = re.sub(r"^\s*(?:\[\d+\]|\d+\.)\s*", "", ref)
        p = doc.add_paragraph()
        p.alignment = WD_ALIGN_PARAGRAPH.JUSTIFY
        pf = p.paragraph_format
        pf.space_before = Pt(0)
        pf.space_after = Pt(8)
        pf.line_spacing = 1.0
        pf.left_indent = Cm(1.25)
        pf.first_line_indent = Cm(-1.25)
        add_run(p, f"{idx}.\t", size=12)
        add_markdown_runs(p, ref_text, size=12)

    doc.core_properties.title = content["title"]
    doc.core_properties.author = content["author"]
    doc.core_properties.subject = "IT&I(s) 2026 short paper"
    doc.core_properties.keywords = (
        "university course timetabling; ITC 2019; genetic algorithm; benchmark; AcaTime"
    )

    doc.save(OUT)
    print(f"wrote {OUT}")


if __name__ == "__main__":
    main()
