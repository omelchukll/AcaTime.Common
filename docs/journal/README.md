# Journal publication planning — AcaTime GA

This folder contains the **planning** for the journal papers and the first working draft of Paper A. The draft is not submission-ready.

## Documents

1. [`PUBLICATION-PLAN.md`](PUBLICATION-PLAN.md) — strategy, target venues, contribution matrix, overlap/ethics, experiments, figures, timeline, open decisions.
2. [`PAPER-A-KNU-OUTLINE.md`](PAPER-A-KNU-OUTLINE.md) — detailed IMRAD outline for the KNU Visnyk paper (production-oriented AcaTime GA, ~6,500–7,000 words).
3. [`PAPER-B-SCOPUS-OUTLINE.md`](PAPER-B-SCOPUS-OUTLINE.md) — detailed outline for the stronger Scopus paper (ITC 2019 adaptation/benchmarking, ~23–24 pages).
4. [`PAPER-A-DRAFT.md`](PAPER-A-DRAFT.md) — first working draft of Paper A (English IMRAD text, Ukrainian abstract, `[TBD]` markers).
5. [`PAPER-B-DRAFT.md`](PAPER-B-DRAFT.md) — first working draft of Paper B (ITC 2019 transformation, scorer, wall, LNS pipeline, domain adapter, certified comparison; `[TBD]` markers).
6. `postprocess_docx.py` — removes Pandoc bookmark markers (the gray `[ ]` in Word), adds table borders, and justifies body text in the DOCX previews.

## Decision in one sentence

Two **complementary** journal papers, not a short and a long version of the same article:

- **Paper A (KNU Visnyk):** AcaTime GA design, engineering, and production evaluation; ITC only as a short external validation.
- **Paper B (stronger Scopus):** ITC 2019 transformation, independent scorer, constructive wall, LNS pipeline, domain adapter, certified comparison, and negative results.

## Current stage

- Strategy documented.
- Outlines drafted.
- Paper A first working draft: `PAPER-A-DRAFT.md` (~4,400 words; target 6,500–7,000; 13-page preview).
- Paper B first working draft: `PAPER-B-DRAFT.md` (~6,500 words; target 8,000–9,000; 17-page preview).
- Next: compare the two drafts, confirm venues/authorship, define the experimental protocol, then expand each paper.

## Regenerating the paper previews

The DOCX previews are generated from Markdown with Pandoc and then post-processed:

```bash
# Paper A (KNU template)
pandoc PAPER-A-DRAFT.md -o PAPER-A-DRAFT.docx \
  --reference-doc=/path/to/knu-template.docx
python3 postprocess_docx.py

# Paper B (J.UCS template)
pandoc PAPER-B-DRAFT.md -o PAPER-B-DRAFT.docx \
  --reference-doc=/path/to/jucs-template.docx
python3 postprocess_docx.py PAPER-B-DRAFT.docx
```

`postprocess_docx.py` removes the Word bookmarks that appear as gray `[ ]` marks, applies visible borders to all tables, and justifies body text. For Paper B it also removes the J.UCS header fields, which show “Error! Unknown document property” until the final journal metadata is set.

The Markdown uses `$...$` and `$$...$$` for math so Pandoc emits OMML equations. This Pandoc build has the `\[...\]` math extension disabled, so do not switch back to those delimiters.

## Related conference drafts

- [`../taapsd17/paper.pdf`](../taapsd17/paper.pdf) — 80% AcaTime GA / 20% ITC.
- [`../itc-paper/paper.pdf`](../itc-paper/paper.pdf) — 80% ITC / 20% AcaTime GA.
