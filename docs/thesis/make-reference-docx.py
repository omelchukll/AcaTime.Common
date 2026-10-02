#!/usr/bin/env python3
"""
Побудова reference.docx для pandoc -- щоб експортований .docx виглядав так
само, як вихідний `дослідж.docx`.

Проблема: pandoc за замовчуванням підставляє власні стилі (Calibri 12, сині
заголовки, міжрядковий 1.0, вирівнювання по лівому краю). Тому результат
експорту не схожий на оригінал.

Розв'язання: беремо сам `дослідж.docx` за основу і правимо `word/styles.xml`:
  * Normal — Times New Roman 14 pt, вирівнювання по ширині, міжрядковий 1.5,
    відступ першого рядка 1.27 см (усе це в оригіналі вже є, окрім рядка
    та відступу, які в оригіналі задані безпосередньо на абзацах);
  * Heading1-3 — Times New Roman, чорний, 16/14/14 pt жирний (у оригіналі
    заголовки не мають стилів узагалі, тож доводиться додавати);
  * BodyText / FirstParagraph / Compact — щоб pandoc-абзаци отримували те саме
    форматування, що й решта.

Крім стилю «нормальний», окремо обробляється те, що pandoc пише в сам
документ: `w:spacing` та `w:ind` у `<w:pPr>` перекривають стиль, тому їх
потрібно або зняти, або привести до потрібних значень.

Запуск:
    python3 docs/thesis/make-reference-docx.py
Результат:
    docs/thesis/reference.docx
"""

import os
import re
import shutil
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
SRC = os.path.join(REPO, "дослідж.docx")
OUT = os.path.join(HERE, "reference.docx")

# --- виміряні в оригіналі значення ---------------------------------------
FONT = "Times New Roman"
SZ_BODY = "28"        # 14 pt
SZ_H1 = "32"          # 16 pt
LINE_15 = 'w:line="360" w:lineRule="auto"'   # 1.5
FIRST_LINE = 'w:firstLine="720"'             # 1.27 см
BLACK = "000000"


def ppr(extra=""):
    return f"<w:pPr>{extra}</w:pPr>"


def rpr(sz=SZ_BODY, bold=False):
    b = "<w:b/><w:bCs/>" if bold else ""
    return (f"<w:rPr><w:rFonts w:ascii=\"{FONT}\" w:hAnsi=\"{FONT}\" "
            f"w:cs=\"{FONT}\"/><w:color w:val=\"{BLACK}\"/>{b}"
            f"<w:sz w:val=\"{sz}\"/><w:szCs w:val=\"{sz}\"/></w:rPr>")


def style(sid, name, ppr, rpr, based="Normal", nxt="Normal", qformat=True):
    q = "<w:qFormat/>" if qformat else ""
    b = f'<w:basedOn w:val="{based}"/>' if based else ""
    n = f'<w:next w:val="{nxt}"/>' if nxt else ""
    return (f'<w:style w:type="paragraph" w:styleId="{sid}">'
            f'<w:name w:val="{name}"/>{b}{n}{q}{ppr}{rpr}</w:style>')


def patch_styles(xml):
    # 1. Normal: міняємо рядок на 1.5 і додаємо відступ першого рядка
    xml = re.sub(
        r'(<w:style w:type="paragraph" w:default="1" w:styleId="Normal">.*?</w:style>)',
        lambda m: m.group(1)
            .replace('<w:spacing w:line="240" w:lineRule="auto"/>',
                     f'<w:spacing w:before="0" w:after="0" {LINE_15}/>')
            .replace('<w:jc w:val="both"/>',
                     f'<w:ind {FIRST_LINE}/><w:jc w:val="both"/>'),
        xml, count=1, flags=re.S)

    # 2. заголовки: замінюємо на Times New Roman чорного кольору
    def heading(idx, sz, before, after, align):
        return style(
            f"Heading{idx}", f"heading {idx}",
            ppr(f'<w:keepNext/><w:spacing w:before="{before}" w:after="{after}" '
                f'{LINE_15}/><w:ind w:firstLine="0"/><w:jc w:val="{align}"/>'
                f'<w:outlineLvl w:val="{idx-1}"/>'),
            rpr(sz, bold=True))

    new_heads = (heading(1, SZ_H1, 360, 240, "center")
                 + heading(2, SZ_BODY, 280, 160, "left")
                 + heading(3, SZ_BODY, 240, 120, "left"))

    # викидаємо старі Heading1-3 разом із Char-варіантами
    xml = re.sub(r'<w:style w:type="paragraph" w:styleId="Heading[123]">.*?</w:style>',
                 "", xml, flags=re.S)
    xml = re.sub(r'<w:style w:type="character"[^>]*w:styleId="Heading[123]Char"[^>]*>.*?</w:style>',
                 "", xml, flags=re.S)
    xml = xml.replace("</w:styles>", new_heads + "</w:styles>")

    # 3. BodyText / FirstParagraph — pandoc використовує їх для абзаців
    body_text = style(
        "BodyText", "Body Text",
        ppr(f'<w:spacing w:before="0" w:after="0" {LINE_15}/>'
            f'<w:ind {FIRST_LINE}/><w:jc w:val="both"/>'),
        rpr())
    first_para = style(
        "FirstParagraph", "First Paragraph",
        ppr(f'<w:spacing w:before="0" w:after="0" {LINE_15}/>'
            f'<w:ind {FIRST_LINE}/><w:jc w:val="both"/>'),
        rpr())
    xml = re.sub(r'<w:style w:type="paragraph"[^>]*w:styleId="BodyText"[^>]*>.*?</w:style>',
                 body_text, xml, flags=re.S)
    xml = re.sub(r'<w:style w:type="paragraph"[^>]*w:styleId="FirstParagraph"[^>]*>.*?</w:style>',
                 first_para, xml, flags=re.S)
    if 'w:styleId="BodyText"' not in xml:
        xml = xml.replace("</w:styles>", body_text + first_para + "</w:styles>")

    # 4. docDefaults: приберемо Aptos/Calibri як основний шрифт
    xml = re.sub(r'<w:rFonts w:asciiTheme="minorHAnsi"[^/]*/>',
                 f'<w:rFonts w:ascii="{FONT}" w:hAnsi="{FONT}" '
                 f'w:eastAsia="{FONT}" w:cs="{FONT}"/>', xml)
    xml = re.sub(r'(<w:docDefaults>.*?)<w:sz w:val="24"/><w:szCs w:val="24"/>',
                 r'\1<w:sz w:val="28"/><w:szCs w:val="28"/>', xml, flags=re.S)
    # інтервал у docDefaults інакше перекриває стиль Normal (278 = 1.16, after 160)
    xml = xml.replace('<w:spacing w:after="160" w:line="278" w:lineRule="auto"/>',
                     f'<w:spacing w:after="0" w:before="0" {LINE_15}/>')
    return xml


def patch_document(xml):
    """
    Знімаємо пряме форматування абзаців, яке pandoc міг перенести зі стилю
    документа-джерела, щоб воно не перекривало наші стилі.
    """
    # інтервал після абзацу з docDefaults (160) -> 0, рядок -> 1.5
    xml = re.sub(r'<w:spacing w:after="160" w:line="278" w:lineRule="auto"/>',
                 f'<w:spacing w:after="0" {LINE_15}/>', xml)
    # явні одиничні інтервали -> 1.5
    xml = re.sub(r'<w:spacing w:line="240" w:lineRule="auto"/>',
                 f'<w:spacing w:after="0" {LINE_15}/>', xml)
    return xml


def main():
    if not os.path.exists(SRC):
        raise SystemExit(f"джерело не знайдено: {SRC}")

    tmp = OUT + ".tmp"
    with zipfile.ZipFile(SRC) as zin, zipfile.ZipFile(
            tmp, "w", zipfile.ZIP_DEFLATED) as zout:
        for item in zin.infolist():
            data = zin.read(item.filename)
            if item.filename == "word/styles.xml":
                data = patch_styles(data.decode("utf-8")).encode("utf-8")
            elif item.filename == "word/document.xml":
                data = patch_document(data.decode("utf-8")).encode("utf-8")
            elif item.filename.startswith("word/media/"):
                continue          # картинки з оригіналу потрапляють у результат
            elif item.filename == "word/_rels/document.xml.rels":
                # прибираємо посилання на зображення, яких більше немає
                t = data.decode("utf-8")
                t = re.sub(r'<Relationship[^>]*Target="media/[^"]*"[^>]*/>', "", t)
                data = t.encode("utf-8")
            zout.writestr(item, data)

    shutil.move(tmp, OUT)
    print(f"записано {OUT}")


if __name__ == "__main__":
    main()
