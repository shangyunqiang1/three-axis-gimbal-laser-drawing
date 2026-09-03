#!/usr/bin/env python3
"""Build the product-design DOCX from its Markdown source."""

from __future__ import annotations

import re
from pathlib import Path

from docx import Document
from docx.enum.section import WD_SECTION
from docx.enum.table import WD_CELL_VERTICAL_ALIGNMENT, WD_TABLE_ALIGNMENT
from docx.enum.text import WD_ALIGN_PARAGRAPH, WD_BREAK, WD_LINE_SPACING
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Inches, Pt, RGBColor, Twips


ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "doc" / "软件设计" / "三轴云台激光绘图软件功能与产品设计文档_v0.1.md"
OUTPUT = ROOT / "doc" / "软件设计" / "三轴云台激光绘图软件功能与产品设计文档_v0.1.docx"


CONTENT_WIDTH_DXA = 9360
TABLE_INDENT_DXA = 120
CELL_MARGINS_DXA = {"top": 90, "bottom": 90, "start": 120, "end": 120}

INK = "20252A"
BLUE = "2E74B5"
DARK_BLUE = "1F4D78"
MUTED = "667085"
LIGHT_BLUE = "E8EEF5"
LIGHT_GRAY = "F2F4F7"
CALLOUT = "F4F6F9"
BRAND_RED = "C91D2E"
WHITE = "FFFFFF"


def column_widths_from_weights(weights, total_width_dxa):
    total = float(sum(weights))
    widths = [int(round(total_width_dxa * value / total)) for value in weights]
    widths[-1] += total_width_dxa - sum(widths)
    return widths


def ensure_child(parent, tag):
    child = parent.find(qn(tag))
    if child is None:
        child = OxmlElement(tag)
        parent.append(child)
    return child


def set_width(parent, tag, width_dxa):
    node = ensure_child(parent, tag)
    node.set(qn("w:type"), "dxa")
    node.set(qn("w:w"), str(int(width_dxa)))


def apply_table_geometry(
    table,
    column_widths_dxa,
    *,
    table_width_dxa,
    indent_dxa,
    cell_margins_dxa,
):
    widths = [int(value) for value in column_widths_dxa]
    if sum(widths) != int(table_width_dxa):
        raise ValueError("Table columns must sum to the fixed table width")
    table.autofit = False
    table.alignment = WD_TABLE_ALIGNMENT.LEFT
    tbl_pr = table._tbl.tblPr
    set_width(tbl_pr, "w:tblW", table_width_dxa)
    table_indent = ensure_child(tbl_pr, "w:tblInd")
    table_indent.set(qn("w:type"), "dxa")
    table_indent.set(qn("w:w"), str(int(indent_dxa)))
    layout = ensure_child(tbl_pr, "w:tblLayout")
    layout.set(qn("w:type"), "fixed")

    grid = table._tbl.tblGrid
    for child in list(grid):
        grid.remove(child)
    for width in widths:
        grid_col = OxmlElement("w:gridCol")
        grid_col.set(qn("w:w"), str(width))
        grid.append(grid_col)

    for col_idx, width in enumerate(widths):
        table.columns[col_idx].width = Twips(width)
    for row in table.rows:
        for col_idx, cell in enumerate(row.cells):
            width = widths[col_idx]
            cell.width = Twips(width)
            tc_pr = cell._tc.get_or_add_tcPr()
            set_width(tc_pr, "w:tcW", width)
            tc_mar = ensure_child(tc_pr, "w:tcMar")
            for side in ("top", "bottom", "start", "end"):
                margin = ensure_child(tc_mar, f"w:{side}")
                margin.set(qn("w:w"), str(int(cell_margins_dxa[side])))
                margin.set(qn("w:type"), "dxa")


def set_run_font(run, *, size=None, bold=None, italic=None, color=None, code=False):
    ascii_font = "Consolas" if code else "Calibri"
    east_font = "Microsoft YaHei"
    run.font.name = ascii_font
    rpr = run._element.get_or_add_rPr()
    rfonts = rpr.rFonts
    if rfonts is None:
        rfonts = OxmlElement("w:rFonts")
        rpr.insert(0, rfonts)
    rfonts.set(qn("w:ascii"), ascii_font)
    rfonts.set(qn("w:hAnsi"), ascii_font)
    rfonts.set(qn("w:eastAsia"), east_font)
    if size is not None:
        run.font.size = Pt(size)
    if bold is not None:
        run.bold = bold
    if italic is not None:
        run.italic = italic
    if color:
        run.font.color.rgb = RGBColor.from_string(color)


def set_cell_shading(cell, fill):
    tc_pr = cell._tc.get_or_add_tcPr()
    shd = tc_pr.find(qn("w:shd"))
    if shd is None:
        shd = OxmlElement("w:shd")
        tc_pr.append(shd)
    shd.set(qn("w:fill"), fill)


def set_cell_border(cell, color="D0D5DD", size="4"):
    tc_pr = cell._tc.get_or_add_tcPr()
    borders = tc_pr.find(qn("w:tcBorders"))
    if borders is None:
        borders = OxmlElement("w:tcBorders")
        tc_pr.append(borders)
    for edge in ("top", "left", "bottom", "right", "insideH", "insideV"):
        tag = qn(f"w:{edge}")
        node = borders.find(tag)
        if node is None:
            node = OxmlElement(f"w:{edge}")
            borders.append(node)
        node.set(qn("w:val"), "single")
        node.set(qn("w:sz"), size)
        node.set(qn("w:color"), color)


def repeat_table_header(row):
    tr_pr = row._tr.get_or_add_trPr()
    header = OxmlElement("w:tblHeader")
    header.set(qn("w:val"), "true")
    tr_pr.append(header)


def keep_with_next(paragraph):
    paragraph.paragraph_format.keep_with_next = True


def add_page_field(paragraph):
    paragraph.alignment = WD_ALIGN_PARAGRAPH.RIGHT
    run = paragraph.add_run("第 ")
    set_run_font(run, size=8.5, color=MUTED)
    begin = OxmlElement("w:fldChar")
    begin.set(qn("w:fldCharType"), "begin")
    instr = OxmlElement("w:instrText")
    instr.set(qn("xml:space"), "preserve")
    instr.text = " PAGE "
    separate = OxmlElement("w:fldChar")
    separate.set(qn("w:fldCharType"), "separate")
    display = OxmlElement("w:t")
    display.text = "1"
    end = OxmlElement("w:fldChar")
    end.set(qn("w:fldCharType"), "end")
    field_run = paragraph.add_run()
    field_run._r.extend([begin, instr, separate, display, end])
    set_run_font(field_run, size=8.5, color=MUTED)
    tail = paragraph.add_run(" 页")
    set_run_font(tail, size=8.5, color=MUTED)


def configure_document(
    doc: Document,
    *,
    header_text="三轴云台激光绘图上位机软件  |  功能与产品设计",
):
    section = doc.sections[0]
    section.page_width = Inches(8.5)
    section.page_height = Inches(11)
    section.top_margin = Inches(1)
    section.bottom_margin = Inches(1)
    section.left_margin = Inches(1)
    section.right_margin = Inches(1)
    section.header_distance = Inches(0.492)
    section.footer_distance = Inches(0.492)

    styles = doc.styles
    normal = styles["Normal"]
    normal.font.name = "Calibri"
    normal.font.size = Pt(11)
    normal.font.color.rgb = RGBColor.from_string(INK)
    normal._element.rPr.rFonts.set(qn("w:ascii"), "Calibri")
    normal._element.rPr.rFonts.set(qn("w:hAnsi"), "Calibri")
    normal._element.rPr.rFonts.set(qn("w:eastAsia"), "Microsoft YaHei")
    normal.paragraph_format.space_before = Pt(0)
    normal.paragraph_format.space_after = Pt(6)
    normal.paragraph_format.line_spacing = 1.25
    normal.paragraph_format.widow_control = True

    title = styles["Title"]
    title.font.name = "Calibri"
    title.font.size = Pt(24)
    title.font.bold = True
    title.font.color.rgb = RGBColor.from_string(INK)
    title._element.rPr.rFonts.set(qn("w:eastAsia"), "Microsoft YaHei")
    title.paragraph_format.space_before = Pt(0)
    title.paragraph_format.space_after = Pt(8)
    title.paragraph_format.line_spacing = 1.0

    heading_tokens = {
        "Heading 1": (16, BLUE, 18, 10),
        "Heading 2": (13, BLUE, 14, 7),
        "Heading 3": (12, DARK_BLUE, 10, 5),
        "Heading 4": (11, DARK_BLUE, 8, 4),
    }
    for name, (size, color, before, after) in heading_tokens.items():
        style = styles[name]
        style.font.name = "Calibri"
        style.font.size = Pt(size)
        style.font.bold = True
        style.font.color.rgb = RGBColor.from_string(color)
        style._element.rPr.rFonts.set(qn("w:eastAsia"), "Microsoft YaHei")
        style.paragraph_format.space_before = Pt(before)
        style.paragraph_format.space_after = Pt(after)
        style.paragraph_format.line_spacing = 1.1
        style.paragraph_format.keep_with_next = True
        style.paragraph_format.keep_together = True

    for list_name in ("List Bullet", "List Number"):
        style = styles[list_name]
        style.font.name = "Calibri"
        style.font.size = Pt(11)
        style._element.rPr.rFonts.set(qn("w:eastAsia"), "Microsoft YaHei")
        style.paragraph_format.left_indent = Inches(0.375)
        style.paragraph_format.first_line_indent = Inches(-0.188)
        style.paragraph_format.space_after = Pt(4)
        style.paragraph_format.line_spacing = 1.25

    header = section.header
    hp = header.paragraphs[0]
    hp.text = ""
    hp.paragraph_format.space_after = Pt(0)
    run = hp.add_run(header_text)
    set_run_font(run, size=8.5, color=MUTED)

    footer = section.footer
    fp = footer.paragraphs[0]
    fp.text = ""
    fp.paragraph_format.space_before = Pt(0)
    add_page_field(fp)


INLINE_RE = re.compile(r"(\*\*.+?\*\*|`.+?`)")


def add_inline(paragraph, text, *, default_size=11, color=INK):
    for part in INLINE_RE.split(text):
        if not part:
            continue
        if part.startswith("**") and part.endswith("**"):
            run = paragraph.add_run(part[2:-2])
            set_run_font(run, size=default_size, bold=True, color=color)
        elif part.startswith("`") and part.endswith("`"):
            run = paragraph.add_run(part[1:-1])
            set_run_font(run, size=max(default_size - 0.5, 8), color=DARK_BLUE, code=True)
        else:
            run = paragraph.add_run(part)
            set_run_font(run, size=default_size, color=color)


def parse_table_row(line):
    return [cell.strip() for cell in line.strip().strip("|").split("|")]


def is_separator_row(cells):
    return all(re.fullmatch(r":?-{3,}:?", c.replace(" ", "")) for c in cells)


def table_widths(rows):
    cols = len(rows[0])
    headers = rows[0]
    if cols == 2:
        weights = [0.25, 0.75]
    elif cols == 3:
        weights = [0.18, 0.27, 0.55]
    elif cols == 4 and headers[:2] == ["ID", "需求"]:
        weights = [0.13, 0.52, 0.10, 0.25]
    elif cols == 4 and headers[:2] == ["验收项", "对应需求"]:
        weights = [0.20, 0.18, 0.27, 0.35]
    elif cols == 4:
        weights = [0.16, 0.25, 0.25, 0.34]
    else:
        weights = [1 / cols] * cols
    return column_widths_from_weights(weights, CONTENT_WIDTH_DXA)


def add_table(doc, rows, table_index):
    table = doc.add_table(rows=1, cols=len(rows[0]))
    table.style = "Table Grid"
    table.alignment = 0
    header = table.rows[0]
    for idx, value in enumerate(rows[0]):
        cell = header.cells[idx]
        cell.text = ""
        cell.vertical_alignment = WD_CELL_VERTICAL_ALIGNMENT.CENTER
        set_cell_shading(cell, LIGHT_BLUE if table_index != 1 else BRAND_RED)
        set_cell_border(cell, color="CBD5E1")
        p = cell.paragraphs[0]
        p.paragraph_format.space_before = Pt(0)
        p.paragraph_format.space_after = Pt(0)
        p.alignment = WD_ALIGN_PARAGRAPH.LEFT
        add_inline(p, value, default_size=9.5, color=WHITE if table_index == 1 else INK)
        for run in p.runs:
            run.bold = True
    repeat_table_header(header)

    for row_idx, values in enumerate(rows[1:], start=1):
        row = table.add_row()
        for col_idx, value in enumerate(values):
            cell = row.cells[col_idx]
            cell.text = ""
            cell.vertical_alignment = WD_CELL_VERTICAL_ALIGNMENT.TOP
            if row_idx % 2 == 0 and table_index != 1:
                set_cell_shading(cell, "FAFBFC")
            set_cell_border(cell, color="D0D5DD")
            p = cell.paragraphs[0]
            p.paragraph_format.space_before = Pt(0)
            p.paragraph_format.space_after = Pt(0)
            p.paragraph_format.line_spacing = 1.12
            add_inline(p, value, default_size=9.2 if len(values) >= 4 else 9.5)

    apply_table_geometry(
        table,
        table_widths(rows),
        table_width_dxa=CONTENT_WIDTH_DXA,
        indent_dxa=TABLE_INDENT_DXA,
        cell_margins_dxa=CELL_MARGINS_DXA,
    )
    after = doc.add_paragraph()
    after.paragraph_format.space_before = Pt(0)
    after.paragraph_format.space_after = Pt(2)
    return table


def add_callout(doc, text):
    p = doc.add_paragraph()
    p.paragraph_format.left_indent = Inches(0.15)
    p.paragraph_format.right_indent = Inches(0.08)
    p.paragraph_format.space_before = Pt(8)
    p.paragraph_format.space_after = Pt(12)
    p.paragraph_format.line_spacing = 1.2
    p_pr = p._p.get_or_add_pPr()
    shd = OxmlElement("w:shd")
    shd.set(qn("w:fill"), CALLOUT)
    p_pr.append(shd)
    borders = OxmlElement("w:pBdr")
    left = OxmlElement("w:left")
    left.set(qn("w:val"), "single")
    left.set(qn("w:sz"), "18")
    left.set(qn("w:space"), "6")
    left.set(qn("w:color"), BRAND_RED)
    borders.append(left)
    p_pr.append(borders)
    add_inline(p, text, default_size=10.5)


def add_kicker(doc, text="PRODUCT REQUIREMENTS  /  需求评审稿"):
    p = doc.add_paragraph()
    p.paragraph_format.space_before = Pt(10)
    p.paragraph_format.space_after = Pt(4)
    r = p.add_run(text)
    set_run_font(r, size=9, bold=True, color=BRAND_RED)


def add_code_block(doc, lines):
    p = doc.add_paragraph()
    p.paragraph_format.left_indent = Inches(0.15)
    p.paragraph_format.right_indent = Inches(0.08)
    p.paragraph_format.space_before = Pt(5)
    p.paragraph_format.space_after = Pt(10)
    p.paragraph_format.line_spacing = 1.0
    p_pr = p._p.get_or_add_pPr()
    shd = OxmlElement("w:shd")
    shd.set(qn("w:fill"), "F6F8FA")
    p_pr.append(shd)
    for index, line in enumerate(lines):
        if index:
            p.add_run().add_break()
        run = p.add_run(line or " ")
        set_run_font(run, size=8.3, color=DARK_BLUE, code=True)


def render_markdown(
    doc,
    text,
    *,
    kicker="PRODUCT REQUIREMENTS  /  需求评审稿",
    subtitle_text="软件产品需求、交互、安全、运动规划与验收基线",
):
    lines = text.splitlines()
    i = 0
    title_seen = False
    table_index = 0
    while i < len(lines):
        raw = lines[i].rstrip()
        stripped = raw.strip()
        if not stripped:
            i += 1
            continue
        if stripped == "<!-- pagebreak -->":
            doc.add_page_break()
            i += 1
            continue
        if stripped == "---":
            p = doc.add_paragraph()
            p.paragraph_format.space_before = Pt(8)
            p.paragraph_format.space_after = Pt(8)
            i += 1
            continue
        if stripped.startswith("```"):
            i += 1
            code_lines = []
            while i < len(lines) and not lines[i].strip().startswith("```"):
                code_lines.append(lines[i].rstrip())
                i += 1
            if i >= len(lines):
                raise ValueError("Unclosed Markdown code fence")
            i += 1
            add_code_block(doc, code_lines)
            continue
        heading = re.match(r"^(#{1,4})\s+(.+)$", stripped)
        if heading:
            level = len(heading.group(1))
            text_value = heading.group(2)
            if level == 1 and not title_seen:
                add_kicker(doc, kicker)
                p = doc.add_paragraph(style="Title")
                add_inline(p, text_value, default_size=24)
                subtitle = doc.add_paragraph()
                subtitle.paragraph_format.space_after = Pt(16)
                r = subtitle.add_run(subtitle_text)
                set_run_font(r, size=11, color=MUTED)
                title_seen = True
            else:
                # Markdown level 1 is the document title; subsequent levels map
                # to Word's Heading 1..3 hierarchy for navigation and a11y.
                p = doc.add_heading(text_value, level=min(max(level - 1, 1), 3))
                keep_with_next(p)
            i += 1
            continue
        if stripped.startswith("|"):
            raw_rows = []
            while i < len(lines) and lines[i].strip().startswith("|"):
                raw_rows.append(parse_table_row(lines[i]))
                i += 1
            if len(raw_rows) >= 2 and is_separator_row(raw_rows[1]):
                raw_rows.pop(1)
            if not raw_rows or any(len(r) != len(raw_rows[0]) for r in raw_rows):
                raise ValueError("Malformed Markdown table")
            table_index += 1
            add_table(doc, raw_rows, table_index)
            continue
        if stripped.startswith(">"):
            add_callout(doc, stripped[1:].strip())
            i += 1
            continue
        if re.match(r"^-\s+", stripped):
            p = doc.add_paragraph(style="List Bullet")
            add_inline(p, re.sub(r"^-\s+", "", stripped))
            i += 1
            continue
        if re.match(r"^\d+\.\s+", stripped):
            p = doc.add_paragraph(style="List Number")
            add_inline(p, re.sub(r"^\d+\.\s+", "", stripped))
            i += 1
            continue

        paragraph_lines = [stripped]
        i += 1
        while i < len(lines):
            candidate = lines[i].strip()
            if (
                not candidate
                or candidate.startswith(("#", "|", ">", "<!--", "---"))
                or re.match(r"^-\s+", candidate)
                or re.match(r"^\d+\.\s+", candidate)
            ):
                break
            paragraph_lines.append(candidate)
            i += 1
        p = doc.add_paragraph()
        add_inline(p, " ".join(paragraph_lines))


def set_core_properties(doc):
    props = doc.core_properties
    props.title = "三轴云台激光绘图软件功能与产品设计文档"
    props.subject = "上位机软件产品需求、交互、安全、轨迹规划与验收基线"
    props.author = "项目组"
    props.keywords = "三轴云台, 激光绘图, CAD, 轨迹规划, 产品需求"
    props.comments = "V0.1-r5 Demo 对齐评审稿：伺服回零、直接坐标、DH 标定与 DXF/DWG"


def build():
    if not SOURCE.exists():
        raise FileNotFoundError(SOURCE)
    doc = Document()
    configure_document(doc)
    set_core_properties(doc)
    render_markdown(doc, SOURCE.read_text(encoding="utf-8"))
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    doc.save(OUTPUT)
    print(OUTPUT)


if __name__ == "__main__":
    build()
