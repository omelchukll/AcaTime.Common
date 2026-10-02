# Thesis working directory

Working source for the qualification thesis **"Аналіз підходів та методів до
вирішення проблеми формування розкладів в ЗВО"**.

The rule: **Markdown is the source of truth. The `.docx` is a delivery
artifact.** We edit Markdown, and convert to `.docx` at milestones. Nothing is
ever hand-edited in the `.docx` except the Zotero-managed reference list.

Why: the thesis is a 47-page document with 48 equations, 14 tables and 18
figures. Editing OOXML by hand is unreviewable (no diff, no merge) and easy to
corrupt — an early attempt to normalise the extracted tables silently mangled
two equations by splitting on LaTeX escaped spaces (`\ ` inside math). Git gives
us per-paragraph history and reviewable diffs for free, which matters far more
here than in normal prose work.

## Layout

```
docs/thesis/
  README.md              this file
  extract-docx.sh        re-extract the baseline from the source .docx
  normalise-tables.py    pandoc simple tables -> pipe tables; unwrap math tables
  extract-docx.py        paragraph-indexed dump (stable addressing + loss check)
  baseline/
    дослідж.md           extracted, editable Markdown snapshot of the .docx
    paragraph-map.txt    paragraph index -> text, for review by reference
    media/image1..18.png figures
```

`baseline/` is a **snapshot, not the working document**. It exists so that the
current state of the `.docx` is preserved in git before we start rewriting, and
so nothing from the original is lost when we transfer back to a new file.
Chapters 2-4 get rewritten from scratch; when you are ready, the finished
Markdown replaces this snapshot.

## Re-extracting

After editing the `.docx`, run:

```bash
./docs/thesis/extract-docx.sh
```

Then `git diff docs/thesis/baseline/` shows exactly what changed in the source.

Requires `pandoc` (`brew install pandoc`). Python 3.11 stdlib only — no pip
installs needed.

## Exporting to .docx

```bash
cd docs/thesis/baseline
pandoc -f markdown -t docx --resource-path=. -o "дослідж (чернетка).docx" дослідж.md
```

Then paste into the master `.docx` so the Zotero reference fields survive. Do
not overwrite the master's reference list with a generated one.

## Verified inventory of the baseline

Checked against the source `.docx` (not against an intermediate conversion):

| Item | Source `.docx` | Baseline `.md` | Status |
|---|---|---|---|
| Equations (`m:oMath`) | 48 | 48 | byte-identical, verified by set compare |
| Images | 18 | 18 | all refs resolve to `media/` |
| Tables | 14 | 2 pipe + 12 unwrapped | see note below |
| Text paragraphs | 320 | all present | verified on a normalised word stream |

Note on tables: 12 of the 14 "tables" are one-cell Word wrappers holding a
single `HC*`/`SC*` equation — layout artifacts, not data. They are unwrapped
into standalone display equations. Only 2 are genuine data tables (the Socha
dataset parameters, and the chromosome matrix), and those became pipe tables.

## Two things to know about the source document

1. **It has no Word heading styles at all.** Structure is only implied by bold
   and font size, so there is no table of contents and no navigation pane.
   Worth fixing in the `.docx` at some point.

2. **Yellow highlighting is the author's TODO system.** 22 highlighted spans
   (`[...]{.mark}` in the Markdown) are notes-to-self, not reviewer comments —
   there is no `word/comments.xml` in the file. They survive into the baseline
   deliberately. When rewriting a chapter, each becomes either real prose or a
   tracked task; do not let them leak into the final text.

## Status

- **Ch. 1** (Аналіз проблеми) — written, reasonably complete.
- **Ch. 2** ( Генетична модель) — early draft, describes a textbook GA. The
  implemented system is a memetic/ILS-style post-optimiser with 6 operators;
  the draft predates most of the work. **To be rewritten.**
- **Ch. 3** (Програмна реалізація) — does not exist yet. The strongest material
  in the repo (delta evaluation, exactness gate, parallelism) has no home.
- **Ch. 4** (Експериментальне дослідження) — does not exist yet. 146 benchmark
  runs in `benchmark-results/` and 6 `ALGORITHM-NOTES*.md` files are the source.
- **Перелік посилань** — 22 IEEE refs, managed in Zotero. Leave alone.

Open decisions are tracked in `../../ALGORITHM-NOTES.md` conventions and
discussed in session; see the chapter plan in the commit that introduced this
directory.
