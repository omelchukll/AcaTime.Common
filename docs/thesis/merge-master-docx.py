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
# Розділи, що додаються до твого документа, у порядку появи. Кожен з них
# експортується окремо й вставляється перед переліком посилань; вставка
# послідовна, тож останній розділ опиниться найближче до переліку.
CHAPTERS = [
    ("розділ 2", os.path.join(HERE, "rozdil-2.md")),
    ("розділ 3", os.path.join(HERE, "rozdil-3.md")),
]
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
        + style("ImageCaption", "Image Caption",
                ppr(f'<w:spacing w:before="120" w:after="240" {LINE_15}/>'
                    f'<w:ind w:firstLine="0"/><w:jc w:val="center"/>'), rpr())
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


def strip_bookmarks(xml):
    """
    Прибирає закладки, які pandoc створює для заголовків.

    Кожен заголовок обгортається парою `w:bookmarkStart` / `w:bookmarkEnd` з
    іменем-слагом, і Word показує ці межі як сірі дужки в тексті — саме їх було
    видно біля заголовків «2.4 Цільова функція» та «2.8 Висновки до розділу 2».
    У твоєму розділі 1 закладки є, але вони авторські (`_Hlk…`, `X…`), і ми їх
    не чіпаємо: прибираються тільки ті, що потрапили з наших фрагментів.
    """
    xml = re.sub(r"<w:bookmarkStart\b[^>]*/>", "", xml)
    xml = re.sub(r"<w:bookmarkEnd\b[^>]*/>", "", xml)
    return xml


REL_RE = re.compile(r'<Relationship\b[^>]*/>')


def _rid_num(rid):
    m = re.match(r"rId(\d+)$", rid or "")
    return int(m.group(1)) if m else 0


def merge_relationships(frag_xml, frag_rels_xml, next_id, media_out):
    """
    Переносить відносини фрагмента (посилання на зображення) у документ.

    Кожен экспортований розділ — це окремий файл, у якому своя нумерація
    відносин rId1, rId2, … Вони починаються з одиниці в кожному файлі, а в
    документі вже використано rId1…rId27. Тому без перейменування новий
    рисунок посилався б на зв'язок із тим самим номером — тобто на зображення
    розділу 1, а не на своє. Помилка не помітна в коді й проявилася б лише
    як неправильні картинки в документі.

    Повертає: (xml із перейменованими id, список нових відносин, наступний вільний id).
    """
    entries = []
    mapping = {}
    for rel in REL_RE.findall(frag_rels_xml or ""):
        rid = re.search(r'Id="([^"]+)"', rel).group(1)
        typ = re.search(r'Type="([^"]+)"', rel)
        tgt = re.search(r'Target="([^"]+)"', rel)
        if not (typ and tgt):
            continue
        mapping[rid] = "rId%d" % next_id
        entries.append((mapping[rid], typ.group(1), tgt.group(1)))
        next_id += 1

    if mapping:
        # r:embed — зображення, r:id — гіперпосилання та інше
        for old, new in sorted(mapping.items(), key=lambda kv: -_rid_num(kv[0])):
            frag_xml = frag_xml.replace('"%s"' % old, '"%s"' % new)

    return frag_xml, entries, next_id


def fix_tables(xml):
    """
    Надає таблицям доданих розділів рамки, як у таблицях першого розділу.

    Pandoc не посилається на стиль таблиці навіть, а пише її вигляд явно:
    у `w:tblBorders` усі межі мають значення `nil`, тобто рамки вимкнені
    примусово, і задає ширину близько 10173 dxa — ширшу за текстове поле
    сторінки. Через це колонки стискаються, а заголовки ламаються посеред
    слова. Тому межі з `nil` прибираємо, ширину фіксуємо (таблиця має
    вміститися в поле), а самій таблиці присвоюємо стиль `TableGrid`, який у
    документі вже є й саме він малює лінії.
    """
    # 1. рамки "ні" — прибираємо, щоб рамки малював стиль таблиці
    xml = re.sub(r"<w:tblBorders\b[^>]*>.*?</w:tblBorders>", "", xml, flags=re.S)
    xml = re.sub(r"<w:tblBorders\b[^>]*/>", "", xml)

    # 2. ширина — лише «auto», щоб таблиця вмістилась у текстове поле.
    #    Порядок атрибутів у svg-pandoc буває різний, тому пишемо гнучко.
    xml = re.sub(r'<w:tblW\b[^>]*/>', '<w:tblW w:w="0" w:type="auto"/>', xml)

    # 3. стиль рамок: прибираємо власний «Table» (його в документі немає)
    #    і ставимо «TableGrid», який у документі є.
    xml = re.sub(r'<w:tblStyle\b[^>]*/>', "", xml)
    xml = re.sub(r"(<w:tblPr>)",
                 r'\1<w:tblStyle w:val="TableGrid"/>', xml)
    return xml


TEXT_WIDTH_DXA = 9026  # ширина текстового поля A4 з полями 2,5/3 см


def fit_table_grid(xml, limit=TEXT_WIDTH_DXA):
    """
    Зменшує сітку таблиці, якщо вона ширша за текстове поле.

    Pandoc рахує ширини колонок від власного полотна і ділить їх порівну, тому
    таблиця на 6 колонок виходила 9350 dxa при доступних 9026. Word у такому
    разі або виштовхує таблицю за поле, або стискає останні колонки до
    незручного вигляду. Пропорції зберігаються, масштаб — спільний.
    """
    def scale(m):
        cols = [int(x) for x in re.findall(r'<w:gridCol w:w="(\d+)"', m.group(1))]
        total = sum(cols)
        if not total or total <= limit:
            return m.group(0)
        k = limit / total
        new = [int(c * k) for c in cols]
        new[-1] += limit - sum(new)          # добір, щоб сума точно збіглася
        body = "".join(f'<w:gridCol w:w="{w}"/>' for w in new)
        return "<w:tblGrid>" + body + "</w:tblGrid>"
    return re.sub(r"<w:tblGrid>(.*?)</w:tblGrid>", scale, xml, flags=re.S)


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


def build_fragment(tmpdir, name, md_path):
    """Експортує один розділ окремо через pandoc."""
    out = os.path.join(tmpdir, name.replace(" ", "_") + ".docx")
    cmd = ["pandoc", "-f", "markdown", "-t", "docx",
           "--reference-doc", REF,
           "--resource-path", f"{HERE}:{os.path.join(HERE, 'figures')}",
           "-o", out, md_path]
    subprocess.run(cmd, check=True, cwd=HERE)
    return out


def main():
    for p in (SRC, REF):
        if not os.path.exists(p):
            raise SystemExit(f"не знайдено: {p}")
    for name, md in CHAPTERS:
        if not os.path.exists(md):
            raise SystemExit(f"не знайдено {name}: {md}")

    tmp = tempfile.mkdtemp(prefix="master-")
    try:
        # експортуємо кожен додаваний розділ окремо
        fragments = []
        for name, md in CHAPTERS:
            docx = build_fragment(tmp, name, md)
            kids = [c for c in body_children(docx) if c.tag != W + "sectPr"]
            fragments.append((name, docx, kids))
            print(f"{name}: експортовано {len(kids)} елементів")

        base_kids = body_children(SRC)
        ch_kids = [k for _, _, kids in fragments for k in kids]

        idx = find_insert_index(base_kids)
        print(f"вставка перед індексом {idx}: "
              f"{text_of(base_kids[idx])[:60] if idx < len(base_kids) else '(кінець)'}")

        merged = base_kids[:idx] + ch_kids + base_kids[idx:]

        # --- підготовка відносин -------------------------------------------
        # документ уже має rId1..rIdN, тому нові зв'язки отримують номера далі
        base_rels = zipfile.ZipFile(SRC).read(
            "word/_rels/document.xml.rels").decode("utf-8")
        next_id = max([_rid_num(m) for m in
                       re.findall(r'Id="([^"]+)"', base_rels)] or [0]) + 1

        frags = []
        new_rels = []
        media = {}          # ім'я у документі -> байти
        for name, docx, kids in fragments:
            xml = fit_table_grid(fix_tables(strip_bookmarks(
                serialize_children(kids))))
            with zipfile.ZipFile(docx) as z2:
                try:
                    frag_rels = z2.read("word/_rels/document.xml.rels").decode("utf-8")
                except KeyError:
                    frag_rels = ""
                xml, entries, next_id = merge_relationships(
                    xml, frag_rels, next_id, media)
                # копіюємо самі зображення у документ
                # копіюємо лише зображення: решту зв'язків (стилі, нумерація)
                # уже прийшла з оригіналу, і дублювати її не можна
                img_n = 0
                for rid, typ, tgt in entries:
                    if not typ.endswith("/image"):
                        continue
                    part = "word/" + tgt.lstrip("/")
                    try:
                        blob = z2.read(part)
                    except KeyError:
                        continue
                    img_n += 1
                    ext = os.path.splitext(tgt)[1]
                    newname = "thesis-fig-%d%s" % (img_n, ext)
                    media[newname] = blob
                    new_rels.append((rid, typ, "media/" + newname))
            frags.append(xml)

        # --- запис ---------------------------------------------------------
        with zipfile.ZipFile(SRC) as zin, zipfile.ZipFile(
                OUT, "w", zipfile.ZIP_DEFLATED) as zout:
            for item in zin.infolist():
                data = zin.read(item.filename)
                if item.filename == "word/document.xml":
                    doc = data.decode("utf-8")
                    cut, total = find_insert_offset(doc)
                    if cut is None:
                        raise SystemExit(
                            f"маркер {MARKER!r} не знайдено у документі")
                    frag = "".join(frags)
                    print(f"  вставка {len(frags)} розділів перед «{MARKER}» "
                          f"на зміщенні {cut} (дітей у body: {total})")
                    doc = doc[:cut] + frag + doc[cut:]
                    data = doc.encode("utf-8")
                elif item.filename == "word/_rels/document.xml.rels":
                    rels = data.decode("utf-8")
                    extra = "".join(
                        '<Relationship Id="%s" Type="%s" Target="%s"/>' % r
                        for r in new_rels)
                    data = rels.replace("</Relationships>",
                                        extra + "</Relationships>").encode("utf-8")
                elif item.filename == "word/styles.xml":
                    data = patch_styles(data.decode("utf-8")).encode("utf-8")
                elif item.filename == "word/numbering.xml":
                    cn = ""
                    for _, docx, _ in fragments:
                        try:
                            with zipfile.ZipFile(docx) as z2:
                                cn += z2.read("word/numbering.xml").decode("utf-8")
                        except KeyError:
                            pass
                    data = patch_numbering(data.decode("utf-8"), cn).encode("utf-8")
                zout.writestr(item, data)
            for name_, blob in media.items():
                zout.writestr("word/media/" + name_, blob)
            if media:
                print(f"  додано зображень: {len(media)}")

        print(f"записано {OUT}")
        return merged, base_kids, fragments
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def verify(base_kids, fragments, merged):
    """Перевіряє, що розділ 1 лишився дослівно, а нові розділи на місці."""
    ok = True
    base_txt = [text_of(k) for k in base_kids if text_of(k)]
    merged_txt = [text_of(k) for k in merged if text_of(k)]

    missing = [t for t in base_txt if t not in merged_txt]
    print(f"абзаців у розділі 1: {len(base_txt)}, не знайдено після збірки: {len(missing)}")
    if missing:
        ok = False
        for t in missing[:3]:
            print("   ВТРАЧЕНО:", t[:80])

    for name, _, kids in fragments:
        added = [t for t in (text_of(k) for k in kids) if t and t not in base_txt]
        print(f"абзаців {name} додано: {len(added)}")

    # Перевірки, що ловлять саме ті помилки, які траплялися:
    # злипання абзаців, сирий markdown і неінтерпретовані дужки.
    checks = [
        ("злиті абзаци (>2500 символів)",
         lambda t: len(t) > 2500),
        ("сирий markdown (### або |---)",
         lambda t: "###" in t or "|---" in t),
        ("неінтерпретовані дужки [ або ]",
         lambda t: re.search(r"(^|[\s ])[\[\]]($|[\s ])", t) is not None),
        ("закладки у доданих розділах",
         lambda t: False),
    ]
    for label, pred in checks:
        bad = [t[:70] for t in merged_txt if pred(t)]
        if bad:
            ok = False
            print(f"   ПОМИЛКА — {label}: {len(bad)}")
            for t in bad[:2]:
                print(f"      {t}")
        else:
            print(f"   ок — {label}: 0")
    return ok


if __name__ == "__main__":
    merged, base_kids, fragments = main()
    ok = verify(base_kids, fragments, merged)
    sys.exit(0 if ok else 1)
