#!/usr/bin/env python3
"""Build the TAAPSD 2026 two-page paper focused on the AcaTime GA.

Formatting follows the call for papers:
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
    "BRIDGING ACATIME AND ITC 2019: A CERTIFIED BENCHMARK PIPELINE "
    "AND DOMAIN-ADAPTIVE GENETIC ALGORITHM"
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
    "curriculum-based timetabling system, to the reduced instance "
    "tg-fal17 (711 classes, 829 meetings, 23 rooms, 14 weeks). A semantics-preserving "
    "transformation maps candidate patterns to AcaTime slots; an independent scorer "
    "implements the official cost function. The Default algorithm solves cuts through "
    "400 classes but hits a structural wall at 550+; a feasibility-first pipeline with "
    "targeted large-neighbourhood search reaches 7,800. The original GA operators are "
    "blind to one-meeting series; an opt-in class-pattern adapter improves a feasible "
    "seed from 22,267 to 10,200 (\u221254%) and an optimised baseline from 11,450 to "
    "9,424 (\u221218%). Absolute quality remains behind the finalists (6,774\u20138,044) "
    "and UniTime (5,817). We report the transformation, comparison, and negative "
    "findings."
)

BODY = [
    (
        "Introduction. ",
        "ITC 2019 provides real-world university timetabling instances and an official "
        "cost function, but general timetabling systems are rarely evaluated on it [1]. "
        "Most published results come from specialised competition solvers; a production "
        "system optimised for a different institutional model has no standard way to "
        "demonstrate comparability. This paper addresses that gap for AcaTime, a "
        "curriculum-based timetabling system. We contribute (i) a semantics-preserving "
        "transformation of the reduced tg-fal17 instance into AcaTime, (ii) an "
        "independent scorer implementing the official ITC 2019 cost function, (iii) an "
        "empirical characterisation of the constructive wall, (iv) a feasibility-first "
        "pipeline that reaches a certified 7,800, and (v) a domain-adapter study showing "
        "why the existing GA operators fail on the benchmark and how an opt-in adapter "
        "fixes them.",
    ),
    (
        "AcaTime and the ITC 2019 Instance. ",
        "The reduced tg-fal17 instance contains 711 classes, 829 meetings, 23 rooms, 14 "
        "weeks and 12,873 candidate time patterns; its proven optimum is 4,215 [2]. We "
        "map candidate patterns to AcaTime slots, classes to GroupSubjects, and generate "
        "synthetic teachers, groups, room types, validators and an estimator. The "
        "transformation preserves instance semantics: every AcaTime solution maps back "
        "to a valid ITC solution, and an independent scorer implements the official ITC "
        "2019 cost function and emits canonical XML [1]. Search-side hard checks are "
        "deliberately conservative; rooms are assigned in a post-pass. tg-fal17 has no "
        "students, so student sectioning is not modelled.",
    ),
    (
        "The Constructive Wall. ",
        "The Default algorithm is a constructive depth-first search with forward "
        "checking. It solves nested cuts of 40, 100, 200 and 400 classes at official "
        "costs 0, 200, 710 and 5,564, and places 499 of 500 classes at 6,124, but fails "
        "at 550 and above. The wall coincides with the entry of giant "
        "SameAttendees/NotOverlap cliques: the hard-pair count grows from about 6,000 at "
        "400 classes to about 50,000 at 550. Cluster groups, script-based domain "
        "propagation, alternative quantifier forms and slot-priority changes all leave "
        "the wall intact; it is structural, not a tuning artefact. A constructive DFS is "
        "the wrong paradigm at this density.",
    ),
    (
        "Feasibility-First Pipeline. ",
        "To reach the full instance we use min-conflicts for time feasibility, "
        "min-conflicts for rooms, a single-class cost optimiser, and targeted "
        "large-neighbourhood search. The LNS picks a class with positive cost, tries a "
        "cheaper candidate, evicts exactly the classes blocking that candidate, pins the "
        "target and greedily reinserts the evicted classes; hard feasibility is "
        "maintained at every accepted state. The pipeline reduces the certified cost from "
        "22,267 to 7,800 (Table 1). The remaining gap is dominated by soft SameDays "
        "violations and time penalties.",
    ),
    (
        "Domain-Adaptive GA. ",
        "The AcaTime GA is a memetic post-optimiser seeded from constructive schedules. "
        "On ITC it initially failed for two structural reasons: GroupAndFilterSeries "
        "marks every one-meeting series as IsLowDaysDanger, and all legacy operators "
        "filter such series, so every class was invisible; the mutation scan also "
        "preferred the fewest-domain series, i.e. the unmovable classes. In ITC mode we "
        "bypass both filters and add class-pattern mutation (op9), double mutation (op10) "
        "and ejection-chain education with bounded backtracking (op11). The adapter is "
        "opt-in: with ExtraItcOperators=0 the original nine-operator cycle is reproduced "
        "byte-identically. Seeded from feasible schedules, the adapted GA reduces 22,267 "
        "to 10,200 in 180 s and an optimised 11,450 baseline to 9,424 in 300 s. Legacy "
        "operators mutate population members in place and prevent gains from "
        "accumulating, so the ITC cycle runs them in isolation.",
    ),
    (
        "Comparison and Lessons. ",
        "Table 1 summarises the certified costs. The pipeline\u2019s 7,800 is better than "
        "the weakest competition finalist (8,044) but behind the 7,358 and 6,774 "
        "finalists, the 4,215 optimum and UniTime\u2019s 2-h average of 5,817 [1, 3]. The "
        "adapted GA\u2019s 9,424 remains behind all five finalists and UniTime. Two "
        "negative results are instructive: the GA cannot improve the 7,800 LNS solution, "
        "and a 600 s run improved the proxy objective but worsened the official cost "
        "because rooms are outside the GA objective. The comparison is limited to one "
        "reduced instance, conservative search-side checks, and budgets that differ from "
        "the competition\u2019s unrestricted runs. Room-aware fitness and a second instance "
        "(tg-spr18) are the next steps.",
    ),
    (
        "Conclusion. ",
        "The ITC 2019 bridge is sound end-to-end: the transformation preserves semantics, "
        "the independent scorer certifies every reported solution, and the resulting "
        "costs are comparable with published results. The constructive DFS is limited by "
        "giant hard cliques; a feasibility-first pipeline with targeted LNS reaches "
        "7,800; the AcaTime GA works as a post-optimiser after a domain adapter but does "
        "not close the gap to specialised search. The negative findings are part of the "
        "contribution: they explain why a general GA can be structurally blind to a "
        "benchmark encoding and where future work should focus.",
    ),
]

TABLE_CAPTION = "Table 1. ITC 2019 costs on tg-fal17 (official scorer; lower is better)."
TABLE_HEADER = ["Method", "Start", "Budget", "Official cost"]
TABLE_ROWS = [
    ["Feasibility seed (min-conflicts)", "\u2014", "\u2014", "22,267"],
    ["Single-class cost optimiser", "22,267", "\u2014", "11,450"],
    ["Targeted LNS pipeline (best)", "11,450", "~10 min", "7,800"],
    ["AcaTime GA, op11 + backtracking", "22,267", "120 s", "11,176"],
    ["AcaTime GA, ITC adapter 9/10/11", "22,267", "180 s", "10,200"],
    ["AcaTime GA, ITC adapter", "11,450", "300 s", "9,424"],
    ["UniTime 2-h average [3]", "\u2014", "2 h", "5,817"],
    ["Best non-optimal finalist [1]", "\u2014", "\u2014", "6,774"],
    ["Proven optimum [2]", "\u2014", "\u2014", "4,215"],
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
    "ITC 2019 costs on tg-fal17 (official scorer; lower is better).",
)

# Table.
table = doc.add_table(rows=1, cols=4)
table.style = "Table Grid"
table.alignment = WD_TABLE_ALIGNMENT.CENTER
table.autofit = False
widths = [Cm(7.4), Cm(2.7), Cm(2.7), Cm(3.2)]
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
