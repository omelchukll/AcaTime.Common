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
    "THE ACATIME HYBRID GENETIC ALGORITHM FOR UNIVERSITY COURSE "
    "TIMETABLING: DESIGN, ENGINEERING, AND PRACTICAL RESULTS"
)
AUTHOR = "Daniil Miroshnykov, PhD student"
AFFILIATION = (
    "Taras Shevchenko National University of Kyiv, Faculty of Computer Science "
    "and Cybernetics, Department of Theory and Technology of Programming"
)
ADDRESS = "4d Akademika Hlushkova Ave., Kyiv 03022, Ukraine"
EMAIL = "E-mail: daniilmiroshnykov@knu.ua"

ABSTRACT = (
    "University course timetabling (UCTP) is a hard combinatorial problem whose "
    "practical solvers must balance quality with a short planning budget. We present "
    "the AcaTime hybrid genetic algorithm (GA), a production solver for "
    "curriculum-based timetabling. The GA combines constructive seeding, series "
    "mutation, swaps, ejection-chain relocation, destroy-repair, islands, horizontal "
    "gene transfer and exact cheap delta evaluation. Copy-on-write state and clone "
    "elision keep the search within a 60 s budget. On faculty-scale data (830 groups, "
    "7,485 slots), 17 validation runs improve the Default schedule by 22\u201381%; a "
    "representative run raises 199,180 to 256,450 (+28.7%) in 62.5 s. A brief ITC "
    "2019 validation shows the design generalises but needs a class-pattern adapter; "
    "the adapted GA improves a feasible seed by 54% and an optimised baseline by 18%. "
    "The paper discusses the engineering lessons and the boundary to specialised "
    "solvers."
)

BODY = [
    (
        "Introduction. ",
        "University course timetabling (UCTP) assigns classes to time slots and "
        "rooms under hard constraints while minimising soft penalties. It is NP-hard "
        "and strongly institution-specific; practical systems must produce acceptable "
        "schedules within minutes, not hours, and must accommodate institutional rules "
        "that change between faculties and semesters [1, 2]. Metaheuristics are the "
        "dominant practical approach, but a solver tuned for one university is rarely "
        "validated outside its home data. This paper describes the AcaTime hybrid "
        "genetic algorithm (GA), a production-oriented post-optimiser for "
        "curriculum-based timetabling, the engineering that made it fast enough for "
        "production, and the measured gains on a faculty-scale dataset. A brief "
        "external validation on ITC 2019 is included; the full benchmark study is "
        "reported separately.",
    ),
    (
        "The AcaTime Genetic Algorithm. ",
        "AcaTime represents a season as weekly series of lessons and keeps hard "
        "constraints and objective terms in user-defined scripts. The Default "
        "algorithm is a constructive depth-first search with forward checking. The "
        "GA is a memetic post-optimiser: it seeds a population from several Default "
        "runs and applies short- and long-series mutation, group and teacher swaps, "
        "ejection-chain relocation, destroy-repair and hotspot-targeted moves. An "
        "island model and horizontal gene transfer maintain diversity, while the best "
        "individual is frozen as a clone snapshot so in-place operators cannot degrade "
        "it. The genome is an assignment of series to (day, slot) domains; the search "
        "is time-bound and uses a 60 s budget in production.",
    ),
    (
        "Engineering for Production. ",
        "The main obstacle was the cost of evaluating user scripts. Cheap delta "
        "evaluation decomposes script-defined rules into cell-level contributions and "
        "recomputes only affected terms; runtime verification keeps the result exact. "
        "On the current season it gives 6.5\u00d7\u201316.3\u00d7 faster exact move "
        "evaluation. Copy-on-write domain state and clone elision reduce clone cost "
        "from 52 s to 13.6 s and raise the iteration count from 198 to 894 in the same "
        "budget; a clone-drift fix raises it further to 1,361. Parallel lineages add "
        "17% mean delta. These changes make a 60 s run evaluate thousands of moves "
        "instead of tens, without changing the semantics of the objective.",
    ),
    (
        "Production Results. ",
        "On a faculty-scale dataset (830 groups, 7,485 slots), the August\u2013September "
        "campaign used 183 benchmark runs for tuning; the final 17 validation runs "
        "improved the best Default schedule by 22\u201381%. A representative run "
        "evaluated 2,866 mutations in 62.5 s and raised 199,180 to 256,450 (+28.7%); "
        "a second run raised seeds of 175,100 / 143,430 / 186,550 to 247,750 (+33%). "
        "The gain is therefore not a single lucky run, although the stochastic spread "
        "is wide. The GA is an optional algorithm in the AcaTime generator; the Default "
        "algorithm and existing deployments are unaffected. Table 1 summarises the "
        "engineering measurements and the representative production result.",
    ),
    (
        "Design Lessons. ",
        "Three engineering choices mattered most. First, exact delta evaluation removed "
        "the script interpreter from the inner loop without approximating the objective. "
        "Second, copy-on-write state and clone elision made deep copies cheap enough for "
        "a large neighbourhood, while the clone-drift fix kept cached deltas consistent. "
        "Third, a time-bound loop with a frozen best snapshot prevented in-place "
        "operators from eroding the incumbent. Not every mechanism paid off: "
        "destroy-repair and horizontal gene transfer were sensitive to state management, "
        "and naive portfolio mixing prevented gains from accumulating. The production "
        "configuration therefore favours a small, well-understood operator set over a "
        "larger adaptive portfolio.",
    ),
    (
        "External Validation on ITC 2019. ",
        "To test generality, we mapped the reduced tg-fal17 instance (711 classes, "
        "829 meetings, 23 rooms, 14 weeks, 12,873 candidate patterns) to AcaTime and "
        "scored solutions with an independent implementation of the official ITC 2019 "
        "cost function. The Default algorithm solves cuts through 400 classes but "
        "fails at 550 and above; the wall is structural. The GA\u2019s original series "
        "operators are blind to the benchmark\u2019s one-meeting series; an opt-in "
        "class-pattern adapter (class scan, double scan, eviction chain with bounded "
        "backtracking) fixes this. The adapted GA improves a feasible seed from 22,267 "
        "to 10,200 (\u221254%) and an optimised 11,450 baseline to 9,424 (\u221218%) "
        "in 300 s. In absolute terms 9,424 remains behind the competition finalists "
        "(6,774\u20138,044) and UniTime\u2019s 2-h average (5,817); the GA is a "
        "post-optimiser, not a replacement for specialised search. The transformation, "
        "scorer and full comparison are reported separately.",
    ),
    (
        "Limitations. ",
        "The production evidence comes from one institution and a stochastic search; "
        "the 22\u201381% range reflects run-to-run and seed variability, not a controlled "
        "comparison across universities. The objective is defined by user scripts, so "
        "the measured gains depend on the rule set and on the quality of the Default "
        "seeds. The ITC validation uses one reduced instance and conservative "
        "search-side checks; it is a generality test, not a claim of benchmark "
        "competitiveness. A multi-institution study and room-aware fitness are left for "
        "future work.",
    ),
    (
        "Conclusion. ",
        "The AcaTime GA combines constructive seeding, local search, population "
        "diversity and exact delta evaluation into a practical post-optimiser. The "
        "engineering work, not a new operator, was the main enabler: exact cheap "
        "evaluation and disciplined state management raised the number of evaluated "
        "moves by an order of magnitude within the same 60 s budget. The ITC validation "
        "shows that the design generalises but is not domain-neutral. Future work "
        "targets room-aware fitness, pattern-level recombination and a multi-institution "
        "evaluation.",
    ),
]

TABLE_CAPTION = "Table 1. Engineering and production measurements."
TABLE_HEADER = ["Area", "Measurement", "Result"]
TABLE_ROWS = [
    ["Evaluation", "Cheap delta evaluation", "6.5\u00d7\u201316.3\u00d7 faster exact move evaluation"],
    ["State", "Copy-on-write cloning", "clone 52 s \u2192 13.6 s; iterations 198 \u2192 894"],
    ["Correctness", "Clone-drift fix", "iterations 894 \u2192 1,361"],
    ["Parallelism", "Parallel lineages", "+17% mean delta"],
    ["Dataset", "Faculty-scale season", "830 groups, 7,485 slots; 17 validation runs, ~60 s"],
    ["Result", "Representative GA run", "199,180 \u2192 256,450 (+28.7%) in 62.5 s"],
]

REFERENCES = [
    (
        "de Werra D. An introduction to timetabling // European Journal of "
        "Operational Research. 1985. Vol. 19, No. 2. P. 151\u2013162. "
        "DOI: 10.1016/0377-2217(85)90167-5."
    ),
    (
        "Lewis R. A survey of metaheuristic-based techniques for university "
        "timetabling problems // OR Spectrum. 2008. Vol. 30, No. 1. P. 167\u2013190. "
        "DOI: 10.1007/s00291-007-0097-0."
    ),
    (
        "Holland J. H. Adaptation in Natural and Artificial Systems. Ann Arbor: "
        "University of Michigan Press, 1975. 183 p."
    ),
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
    "Engineering and production measurements.",
)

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
doc.core_properties.subject = "TAAPSD 2026 conference paper"
doc.core_properties.keywords = (
    "university course timetabling; genetic algorithm; AcaTime; production "
    "scheduling; ITC 2019"
)

doc.save(OUT)
print(f"wrote {OUT}")
