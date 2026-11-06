#!/usr/bin/env python3
"""Build the two-page ITC-focused conference draft.

Formatting follows the TAAPSD-style call:
A4, 2.5 cm margins, Times New Roman 11 pt, single spacing,
1 cm paragraph indent, English abstract up to 10 lines.
"""

from pathlib import Path

from docx import Document
from docx.enum.table import WD_TABLE_ALIGNMENT
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Cm, Pt

OUT = Path(__file__).with_name("paper.docx")

TITLE = (
    "BRIDGING ACATIME AND ITC 2019: CERTIFIED MULTI-INSTANCE RESULTS "
    "AND A DOMAIN-ADAPTIVE GENETIC ALGORITHM"
)
AUTHOR = "Daniil Miroshnykov, PhD student"
AFFILIATION = (
    "Taras Shevchenko National University of Kyiv, Faculty of Computer Science "
    "and Cybernetics, Department of Theory and Technology of Programming"
)
ADDRESS = "4d Akademika Hlushkova Ave., Kyiv 03022, Ukraine"
EMAIL = "E-mail: daniilmiroshnykov@knu.ua"

ABSTRACT = (
    "ITC 2019 provides real-world instances and an official cost function, yet "
    "general timetabling systems are rarely evaluated on it. We adapt AcaTime, a "
    "curriculum-based system, to ITC 2019 with a semantics-preserving transformation "
    "and an independent scorer. On student-free instances we obtain four certified "
    "results. Two are GA-success cases: tg-fal17 reaches 6,889 (chained; "
    "6,919/6,930 independent 600 s) and tg-spr18 reaches 22,180, after room-aware "
    "fitness and domain-specific operators. Two further instances, lums-fal17 and "
    "lums-spr18, are certified feasible seeds (1,602 and 826) but not GA "
    "improvements. The key lesson is that series-oriented operators are structurally "
    "blind to one-meeting classes; an opt-in class-pattern adapter fixes this, and "
    "room-aware fitness is the main quality lever. The tg-fal17 result is 1.7% above "
    "the best non-optimal finalist; tg-spr18 is 1.09x UniTime\u2019s average. "
    "Student-bearing instances and the still-blocked iku-fal17 are left to the full "
    "study."
)

BODY = [
    (
        "Introduction. ",
        "ITC 2019 provides real-world university timetabling instances and an official "
        "cost function, but general timetabling systems are rarely evaluated on it [1]. "
        "Most published results come from specialised competition solvers; a production "
        "system optimised for a different institutional model has no standard way to "
        "demonstrate comparability. We adapt AcaTime, a curriculum-based timetabling "
        "system, and report four certified student-free results: two GA-success cases, "
        "tg-fal17 and tg-spr18, and two additional certified seeds, lums-fal17 and "
        "lums-spr18. The contributions are (i) a semantics-preserving transformation "
        "and independent scorer, (ii) a multi-instance certified evaluation, (iii) a "
        "domain-adapter study explaining why the original GA operators fail, and (iv) a "
        "room-aware fitness layer that turns the GA into an effective post-optimiser on "
        "two instances.",
    ),
    (
        "Related Work. ",
        "ITC 2019 follows a line of timetabling competitions and provides a shared cost "
        "function and validation service [1]. The winning solvers are specialised: a "
        "graph-based MIP/matheuristic, UniTime's iterative forward search, MaxSAT and "
        "simulated annealing [1–3]. Their budgets and hardware differ widely, so "
        "official costs are comparable only when the budget is stated. Benchmark "
        "transformations are less discussed than solvers; a transformation must preserve "
        "instance semantics, map solutions back and provide independent scoring. We treat "
        "the transformation and scorer as first-class contributions, not as an "
        "implementation detail.",
    ),
    (
        "Bridge and Evaluation. ",
        "The reduced instances are mapped to AcaTime by encoding candidate time "
        "patterns as slot domains, classes as GroupSubjects and meetings as one-lesson "
        "series. An independent scorer implements the official ITC 2019 cost function "
        "and emits canonical XML; search-side hard checks are conservative, and rooms "
        "are assigned in a post-pass. Of the 30 ITC 2019 instances, only six are "
        "student-free and directly comparable with the current pipeline. We certify "
        "four of them; the 24 student-bearing instances require student sectioning and "
        "are outside this short paper.",
    ),
    (
        "Two Success Stories. ",
        "On tg-fal17 (711 classes, 829 meetings, 23 rooms, no students), the earlier "
        "LNS pipeline reached 7,800. Room-aware fitness and the ITC adapter then "
        "produced 7,042 best 300 s (median 7,325), 6,919/6,930 independent 600 s and "
        "6,889 chained (600 + 300 s). The reference values are 4,215 optimum, "
        "5,817/6,644 UniTime and 6,774/7,358/8,044 finalists; 6,889 is 1.7% above the "
        "best non-optimal finalist and better than the 7,358 and 8,044 finalists. On "
        "tg-spr18 (676 classes, hard SameRoom and Precedence), the pipeline reached "
        "23,148 and the GA plus final room optimisation reached 22,180 at 600 s. The "
        "references are 12,704 optimum, 16,140/20,418 UniTime and 12,704\u201331,900 "
        "finalists; 22,180 is 1.75x the optimum, 1.37x UniTime\u2019s best and 1.09x "
        "its average.",
    ),
    (
        "What Made It Work. ",
        "The original GA was structurally blind to the benchmark: GroupAndFilterSeries "
        "marks every one-meeting series as IsLowDaysDanger, and all legacy operators "
        "filter such series, so every class was invisible; the mutation scan also "
        "preferred the fewest-domain, unmovable classes. The opt-in adapter bypasses "
        "both filters and adds class-pattern mutation (op9), double mutation (op10) and "
        "eviction-chain education with bounded backtracking (op11). Room-aware fitness "
        "then adds room feasibility and room cost to the GA objective. The headline "
        "uses a per-meeting room relaxation and a final one-room-per-class room pass; "
        "the stricter exact one-room-per-class ablation is weaker (7,053/7,220 at "
        "600 s) and is reported as a caveat, not as the headline.",
    ),
    (
        "Additional Certified Seeds. ",
        "lums-fal17 (502 classes, 97 rooms) reaches a certified 1,602 seed, and "
        "lums-spr18 (487 classes, 73 rooms) reaches 826. These are feasibility/repair "
        "results, not GA improvements: the GA accepted zero moves on the 1,602 seed. "
        "The reference values are 349 best known / 398 UniTime for lums-fal17 and 95 "
        "best known / LB 24 for lums-spr18. We report them as additional certified "
        "student-free seeds, not as competitive results; their room-heavy structure "
        "exposes the missing joint time+room optimisation.",
    ),
    (
        "Scope and Conclusion. ",
        "The bridge is sound end-to-end: the transformation preserves semantics, the "
        "independent scorer certifies every reported solution, and the two success "
        "stories show that a general GA can be effective on ITC after domain and "
        "room-aware adaptation. The claims are deliberately bounded: 6,889 is chained, "
        "not standalone 300 s; 22,180 is 1.09x UniTime\u2019s average; the lums results "
        "are seeds, not GA wins. iku-fal17 remains blocked by joint room feasibility, "
        "iku-spr18 is untried, and student-bearing instances are left to the full "
        "study. The full paper will add the failure analysis, statistics and "
        "multi-instance ablations.",
    ),
]

TABLE_CAPTION = "Table 1. Certified student-free ITC 2019 results (official scorer; lower is better)."
TABLE_HEADER = ["Instance", "Certified", "Budget", "Status"]
TABLE_ROWS = [
    ["tg-fal17", "6,889 chained; 6,919/6,930 independent", "600+300 / 600 s", "GA success"],
    ["tg-spr18", "22,180", "600 s + roomopt", "GA success"],
    ["lums-fal17", "1,602", "LNS seed", "certified seed"],
    ["lums-spr18", "826", "LNS seed", "certified seed"],
]

REFERENCES = [
    (
        "M\u00fcller T., Rudov\u00e1 H., M\u00fcllerov\u00e1 Z. Real-world university course "
        "timetabling at the International Timetabling Competition 2019 // Journal of "
        "Scheduling. 2025. Vol. 28, No. 2. P. 247\u2013267. "
        "DOI: 10.1007/s10951-023-00801-w."
    ),
    (
        "Mikkelsen R. \u00d8., Holm D. S. A parallelized matheuristic for the "
        "International Timetabling Competition 2019 // Journal of Scheduling. 2022. "
        "Vol. 25, No. 4. P. 429\u2013452. DOI: 10.1007/s10951-022-00728-8."
    ),
    (
        "M\u00fcller T. ITC 2019: Preliminary results using the UniTime solver // "
        "Proceedings of the 13th International Conference on the Practice and Theory "
        "of Automated Timetabling (PATAT 2020). 2020. 5 p."
    ),
    (
        "Lewis R. A survey of metaheuristic-based techniques for university "
        "timetabling problems // OR Spectrum. 2008. Vol. 30, No. 1. P. 167\u2013190. "
        "DOI: 10.1007/s00291-007-0097-0."
    ),
    (
        "de Werra D. An introduction to timetabling // European Journal of "
        "Operational Research. 1985. Vol. 19, No. 2. P. 151\u2013162. "
        "DOI: 10.1016/0377-2217(85)90167-5."
    ),
]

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
    add_run(p, lead, bold=True)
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
add_run(
    caption_para,
    "Certified student-free ITC 2019 results (official scorer; lower is better).",
)

# Table.
table = doc.add_table(rows=1, cols=4)
table.style = "Table Grid"
table.alignment = WD_TABLE_ALIGNMENT.CENTER
table.autofit = False
widths = [Cm(2.8), Cm(7.0), Cm(3.2), Cm(3.0)]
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
for ref in REFERENCES:
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.JUSTIFY
    pf = p.paragraph_format
    pf.space_before = Pt(0)
    pf.space_after = Pt(0)
    pf.line_spacing = 1.0
    pf.left_indent = Cm(0.5)
    pf.first_line_indent = Cm(-0.5)
    add_run(p, ref)

# Document properties.
doc.core_properties.title = TITLE
doc.core_properties.author = "Daniil Miroshnykov"
doc.core_properties.subject = "ITC 2019 benchmarking paper draft"
doc.core_properties.keywords = (
    "university course timetabling; ITC 2019; benchmark transformation; "
    "large-neighbourhood search; genetic algorithm; AcaTime"
)

doc.save(OUT)
print(f"wrote {OUT}")
