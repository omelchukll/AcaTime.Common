# TAAPSD 2026 — Paper A

Target: TAAPSD 2026, 2-page English paper, 80% AcaTime GA / 20% ITC.

## Source of truth

Edit **`paper.md`**. The DOCX generator now parses this Markdown file, so your wording is preserved.

```bash
python3 build_paper.py
```

Then export `paper.docx` to PDF (Word) for the final preview.

## Expected Markdown structure

- first line: `# TITLE`
- author block: `**Author**`, affiliation, address, e-mail
- abstract: one plain paragraph after the e-mail
- body: paragraphs beginning with a bold run-in heading, e.g. `**Introduction.** ...`
- table: `**Table 1.** caption`, then a 3-column Markdown table
- references: `**References**`, then one `[n] ...` entry per paragraph

The parser assumes:
- one abstract paragraph;
- 3-column table;
- 5 references or fewer, each starting with `[n]`;
- no extra headings after `**References**`.

If you add/remove sections or change the table shape, the parser may need a small update.

## Current state

- `paper.md` — editable source
- `paper.docx` — generated A4/Times New Roman 11 pt paper
- `paper.pdf` — 2-page preview
- Validation evidence: `https://doi.org/10.5281/zenodo.24199144`
- `build_paper.py` — Markdown → DOCX generator
