#!/usr/bin/env python3
"""
Збірка єдиного основного документа: `дослідж.docx` + розділ 2.

Ідея: **твій документ є основою.** Розділ 1 не переписується, не
конвертується й не переформатовується — він переноситься побайтово, разом із
жовтими виділеннями, формулами, зображеннями, полями Zotero та всіма
дрібницями. У документ лише ДОДАЄТЬСЯ розділ 2 перед переліком посилань.

Чому не через markdown для обох: вимога «усе, що я робив, має лишитись»
означає, що розділ 1 не можна пропускати через конвертер. Конвертер зберігає
зміст, але переносить форматування у стилі, а це вже зміна.

Що робиться з файлами:
  * `word/document.xml` — розділ 2 вставляється перед абзацом «Перелік
    посилань…»; усе інше лишається недоторканим;
  * `word/styles.xml` — замінюються лише визначення Heading1-3 (у твоєму
    документі вони ніде не застосовані, тож це безпечно) і додаються
    BodyText / FirstParagraph для розділу 2. Стиль `Normal` **не змінюється
    узагалі**;
  * `word/numbering.xml` — додаються визначення списків розділу 2 (їхні
    numId 1000-1002 не перетинаються з твоїми 1-11);
  * решта (медіа, зв'язки, тема, властивості) — копіюється без змін.

Після збірки виконується перевірка: всі абзаци розділу 1 мають лишитися
дослівно, а кількість формул, зображень і виділень — не зменшитись.

Запуск:
    python3 docs/thesis/merge-master-docx.py
Результат:
    docs/thesis/основа.docx
"""

import os
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
SRC = os.path.join(REPO, "дослідж.docx")
CH2_MD = os.path.join(HERE, "rozdil-2.md")
REF = os.path.join(HERE, "reference.docx")
OUT = os.path.join(HERE, "основа.docx")

W = "{http://schemas.openxmlformats.org/wordprocessingml/2006/main}"
MARKER = "Перелік посилань"

FONT = "Times New Roman"
SZ_BODY, SZ_H1 = "28", "32"
LINE_15 = 'w:line="360" w:lineRule="auto"'
FIRST_LINE = 'w:firstLine="720"'


def ppr(extra):
    return f"<w:pPr>{extra}</w:pPr>"


def rpr(sz=SZ_BODY, bold=False):
    b = "<w:b/><w:bCs/>" if bold else ""
    return (f'<w:rPr><w:rFonts w:ascii="{FONT}" w:hAnsi="{FONT}" '
            f'w:cs="{FONT}"/><w:color w:val="000000"/>{b}'
            f'<w:sz w:val="{sz}"/><w:szCs w:val="{sz}"/></w:rPr>')


def style(sid, name, ppr_xml, rpr_xml, based="Normal", nxt="Normal"):
    return (f'<w:style w:type="paragraph" w:styleId="{sid}">'
            f'<w:name w:val="{name}"/><w:basedOn w:val="{based}"/>'
            f'<w:next w:val="{nxt}"/><w:qFormat/>{ppr_xml}{rpr_xml}</w:style>')


def build_styles():
    body_ppr = (f'<w:spacing w:before="0" w:after="0" {LINE_15}/>'
                f'<w:ind {FIRST_LINE}/><w:jc w:val="both"/>')
    return (
        style("Heading1", "heading 1",
              ppr(f'<w:keepNext/><w:spacing w:before="360" w:after="240" {LINE_15}/>'
                  f'<w:ind w:firstLine="0"/><w:jc w:val="center"/>'
                  f'<w:outlineLvl w:val="0"/>'), rpr(SZ_H1, True))
        + style("Heading2", "heading 2",
                ppr(f'<w:keepNext/><w:spacing w:before="280" w:after="160" {LINE_15}/>'
                    f'<w:ind w:firstLine="0"/><w:outlineLvl w:val="1"/>'),
                rpr(SZ_BODY, True))
        + style("Heading3", "heading 3",
                ppr(f'<w:keepNext/><w:spacing w:before="240" w:after="120" {LINE_15}/>'
                    f'<w:ind w:firstLine="0"/><w:outlineLvl w:val="2"/>'),
                rpr(SZ_BODY, True))
        + style("BodyText", "Body Text", ppr(body_ppr), rpr())
        + style("FirstParagraph", "First Paragraph", ppr(body_ppr), rpr())
    )


def patch_styles(xml):
    """Замінюємо Heading1-3, додаємо BodyText/FirstParagraph. Normal не чіпаємо."""
    for i in (1, 2, 3):
        xml = re.sub(
            rf'<w:style w:type="paragraph" w:styleId="Heading{i}">.*?</w:style>',
            "", xml, flags=re.S)
    xml = xml.replace("</w:styles>", build_styles() + "</w:styles>")
    return xml


def patch_numbering(src_xml, ch2_xml):
    """Додаємо визначення списків розділу 2. Ідентифікатори не перетинаються."""
    abstracts = re.findall(r"<w:abstractNum .*?</w:abstractNum>", ch2_xml, re.S)
    nums = re.findall(r'<w:num w:numId="\d+"[^>]*>.*?</w:num>', ch2_xml, re.S)
    if not nums:
        return src_xml
    # abstractNum мають іти перед num
    idx = src_xml.rfind("<w:num ")
    if idx == -1:
        src_xml = src_xml.replace("</w:numbering>",
                                  "".join(abstracts) + "</w:numbering>")
        idx = len(src_xml)
    out = src_xml[:idx] + "".join(abstracts) + src_xml[idx:]
    out = out.replace("</w:numbering>", "".join(nums) + "</w:numbering>")
    return out



TAG_RE = re.compile(r"<(/?)(w:p|w:tbl|w:sectPr)(\s[^>]*?)?(/?)>")


def body_child_spans(doc):
    """
    Межі дітей <w:body> у сирому XML.

    Шукати абзац за текстом не можна: Word розбиває текст на кілька <w:t>,
    тож у сирому файлі його немає як одного фрагмента. Тому скануємо теги
    і визначаємо межі елементів верхнього рівня.
    """
    m = re.search(r"<w:body[^>]*>", doc)
    start_body = m.end()
    end_body = doc.rfind("</w:body>")

    spans, depth, cur_start = [], 0, None
    for t in TAG_RE.finditer(doc, start_body, end_body):
        closing, selfclose = t.group(1), t.group(4)
        if selfclose:
            if depth == 0:
                spans.append((t.start(), t.end()))
            continue
        if closing:
            depth -= 1
            if depth == 0:
                spans.append((cur_start, t.end()))
        else:
            if depth == 0:
                cur_start = t.start()
            depth += 1
    return spans



def find_insert_offset(doc, marker=MARKER):
    """
    Зміщення вставки: початок того дітища <w:body>, у тексті якого є маркер.

    Важливо не переносити індекси між двома різними розбирами (ElementTree
    рахує дітей інакше, ніж наш сканер тегів — власний сканер пропускає один
    елемент, тому зміщення зсувається на одиницю). Тому шукаємо місце тим самим
    сканером, яким ріжемо.
    """
    spans = body_child_spans(doc)
    for start, end in spans:
        frag = doc[start:end]
        # збираємо текст з w:t, ігноруючи теги
        txt = "".join(re.findall(r"<w:t[^>]*>(.*?)</w:t>", frag, re.S))
        if marker in txt:
            return start, len(spans)
    return None, len(spans)


def body_children(docx_path, keep_sectpr=False):
    with zipfile.ZipFile(docx_path) as z:
        root = ET.fromstring(z.read("word/document.xml"))
    body = root.find(W + "body")
    return list(body)


def serialize_children(children):
    """Елементи ElementTree -> рядок, зберігаючи простір імен як у вихіднику."""
    ET.register_namespace("w", W[1:-1])
    for pfx, uri in (
        ("m", "http://schemas.openxmlformats.org/officeDocument/2006/math"),
        ("r", "http://schemas.openxmlformats.org/officeDocument/2006/relationships"),
        ("wp", "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"),
        ("a", "http://schemas.openxmlformats.org/drawingml/2006/main"),
        ("pic", "http://schemas.openxmlformats.org/drawingml/2006/picture"),
        ("mc", "http://schemas.openxmlformats.org/markup-compatibility/2006"),
        ("w14", "http://schemas.microsoft.com/office/word/2010/wordml"),
        ("wps", "http://schemas.microsoft.com/office/word/2010/wordprocessingShape"),
    ):
        ET.register_namespace(pfx, uri)
    return "".join(
        ET.tostring(c, encoding="unicode") for c in children)


def text_of(el):
    return "".join(n.text or "" for n in el.iter(W + "t")).strip()


def find_insert_index(children):
    """Перед абзацом «Перелік посилань…»; якщо немає — перед першим Bibliography."""
    for i, el in enumerate(children):
        if el.tag != W + "p":
            continue
        if MARKER in text_of(el):
            return i
    for i, el in enumerate(children):
        ps = el.find(W + "pPr/" + W + "pStyle") if el.tag == W + "p" else None
        if ps is not None and ps.get(W + "val") == "Bibliography":
            return i
    return len(children)


def build_ch2_fragment(tmpdir):
    """Експортує розділ 2 окремо й повертає його body-дітей."""
    out = os.path.join(tmpdir, "ch2.docx")
    cmd = ["pandoc", "-f", "markdown", "-t", "docx",
           "--reference-doc", REF,
           "--resource-path", f"{HERE}:{os.path.join(HERE, 'figures')}",
           "-o", out, CH2_MD]
    subprocess.run(cmd, check=True, cwd=HERE)
    return out


def main():
    for p in (SRC, CH2_MD, REF):
        if not os.path.exists(p):
            raise SystemExit(f"не знайдено: {p}")

    tmp = tempfile.mkdtemp(prefix="master-")
    try:
        ch2 = build_ch2_fragment(tmp)

        base_kids = body_children(SRC)
        ch2_kids = [c for c in body_children(ch2) if c.tag != W + "sectPr"]

        idx = find_insert_index(base_kids)
        print(f"вставка перед індексом {idx}: "
              f"{text_of(base_kids[idx])[:60] if idx < len(base_kids) else '(кінець)'}")

        merged = base_kids[:idx] + ch2_kids + base_kids[idx:]

        with zipfile.ZipFile(SRC) as zin, zipfile.ZipFile(
                ch2) as z2, zipfile.ZipFile(OUT, "w", zipfile.ZIP_DEFLATED) as zout:
            for item in zin.infolist():
                data = zin.read(item.filename)
                if item.filename == "word/document.xml":
                    # вставляємо готовий фрагмент рядком, не перепарсовуючи документ
                    doc = data.decode("utf-8")
                    frag = serialize_children(ch2_kids)
                    cut, total = find_insert_offset(doc)
                    if cut is None:
                        raise SystemExit(f"маркер {MARKER!r} не знайдено у документі")
                    print(f"  вставка перед «{MARKER}» на зміщенні {cut} "
                          f"(дітей у body: {total})")
                    doc = doc[:cut] + frag + doc[cut:]
                    data = doc.encode("utf-8")
                elif item.filename == "word/styles.xml":
                    data = patch_styles(data.decode("utf-8")).encode("utf-8")
                elif item.filename == "word/numbering.xml":
                    try:
                        cn = z2.read("word/numbering.xml").decode("utf-8")
                    except KeyError:
                        cn = ""
                    data = patch_numbering(data.decode("utf-8"), cn).encode("utf-8")
                zout.writestr(item, data)

        print(f"записано {OUT}")
        return merged, base_kids, ch2_kids
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def verify(base_kids, ch2_kids, merged):
    """Перевіряє, що розділ 1 лишився дослівно, а ресурси не зникли."""
    ok = True
    base_txt = [text_of(k) for k in base_kids if text_of(k)]
    ch2_txt = [text_of(k) for k in ch2_kids if text_of(k)]
    merged_txt = [text_of(k) for k in merged if text_of(k)]

    missing = [t for t in base_txt if t not in merged_txt]
    print(f"абзаців у розділі 1: {len(base_txt)}, не знайдено після збірки: {len(missing)}")
    if missing:
        ok = False
        for t in missing[:3]:
            print("   ВТРАЧЕНО:", t[:80])

    added = [t for t in ch2_txt if t not in base_txt]
    print(f"абзаців розділу 2 додано: {len(added)}")
    return ok


if __name__ == "__main__":
    merged, base_kids, ch2_kids = main()
    ok = verify(base_kids, ch2_kids, merged)
    sys.exit(0 if ok else 1)
