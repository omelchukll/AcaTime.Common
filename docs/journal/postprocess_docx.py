#!/usr/bin/env python3
"""Post-process the Pandoc-generated Paper A DOCX.

- removes Word bookmark markers (the gray [ ] marks in Word);
- adds visible borders and compact margins to all tables;
- bolds and repeats table header rows.
"""

import sys
from pathlib import Path

from docx import Document
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml import OxmlElement
from docx.oxml.ns import qn

DOCX = (
    Path(sys.argv[1])
    if len(sys.argv) > 1
    else Path(__file__).with_name("PAPER-A-DRAFT.docx")
)


def remove_bookmarks(doc):
    body = doc.element.body
    removed = 0
    for tag in ("w:bookmarkStart", "w:bookmarkEnd"):
        for element in list(body.iter(qn(tag))):
            element.getparent().remove(element)
            removed += 1
    return removed


def add_table_borders(table):
    tbl_pr = table._tbl.tblPr
    for old in tbl_pr.findall(qn("w:tblBorders")):
        tbl_pr.remove(old)

    borders = OxmlElement("w:tblBorders")
    for edge in ("top", "left", "bottom", "right", "insideH", "insideV"):
        element = OxmlElement(f"w:{edge}")
        element.set(qn("w:val"), "single")
        element.set(qn("w:sz"), "6")  # 0.75 pt
        element.set(qn("w:space"), "0")
        element.set(qn("w:color"), "808080")
        borders.append(element)

    # tblBorders belongs after tblW/tblInd and before tblLayout/tblCellMar.
    anchor = None
    for tag in ("w:tblLayout", "w:tblCellMar", "w:tblLook"):
        anchor = tbl_pr.find(qn(tag))
        if anchor is not None:
            break
    if anchor is not None:
        anchor.addprevious(borders)
    else:
        tbl_pr.append(borders)


def add_cell_margins(table):
    tbl_pr = table._tbl.tblPr
    for old in tbl_pr.findall(qn("w:tblCellMar")):
        tbl_pr.remove(old)

    margins = OxmlElement("w:tblCellMar")
    for edge, width in (("top", 30), ("left", 80), ("bottom", 30), ("right", 80)):
        element = OxmlElement(f"w:{edge}")
        element.set(qn("w:w"), str(width))
        element.set(qn("w:type"), "dxa")
        margins.append(element)

    anchor = tbl_pr.find(qn("w:tblLook"))
    if anchor is not None:
        anchor.addprevious(margins)
    else:
        tbl_pr.append(margins)


def style_header_row(table):
    if not table.rows:
        return
    header = table.rows[0]
    tr_pr = header._tr.get_or_add_trPr()
    if tr_pr.find(qn("w:tblHeader")) is None:
        tr_pr.append(OxmlElement("w:tblHeader"))
    for cell in header.cells:
        for paragraph in cell.paragraphs:
            for run in paragraph.runs:
                run.bold = True


def remove_headers(doc):
    """Remove header references (used for the J.UCS preview, whose fields
    depend on journal metadata that is not present in the draft)."""
    removed = 0
    for section in doc.sections:
        sect_pr = section._sectPr
        for reference in list(sect_pr.findall(qn("w:headerReference"))):
            sect_pr.remove(reference)
            removed += 1
    return removed


def justify_body(doc):
    """Justify body text, leaving headings, lists, code and metadata alone."""
    start = 0
    for index, paragraph in enumerate(doc.paragraphs):
        if (
            paragraph.style.name.lower().startswith("heading")
            and paragraph.text.strip().lower() == "abstract"
        ):
            start = index
            break

    justified = 0
    for paragraph in doc.paragraphs[start + 1:]:
        if not paragraph.text.strip():
            continue
        style = paragraph.style.name.lower()
        if style.startswith(("heading", "title")):
            continue
        if "source" in style or "verbatim" in style:
            continue
        ppr = paragraph._p.pPr
        if ppr is not None and ppr.numPr is not None:
            continue
        paragraph.alignment = WD_ALIGN_PARAGRAPH.JUSTIFY
        justified += 1
    return justified


def main():
    doc = Document(DOCX)
    removed = remove_bookmarks(doc)
    removed_headers = 0
    if DOCX.name.startswith("PAPER-B"):
        removed_headers = remove_headers(doc)
    for table in doc.tables:
        add_table_borders(table)
        add_cell_margins(table)
        style_header_row(table)
    justified = justify_body(doc)
    doc.save(DOCX)
    print(
        f"removed {removed} bookmark elements and {removed_headers} header references; "
        f"styled {len(doc.tables)} tables; justified {justified} paragraphs"
    )


if __name__ == "__main__":
    main()
