#!/usr/bin/env python3
"""Build the WPF technical-design DOCX from its Markdown source."""

from pathlib import Path

from docx import Document

from build_product_design_doc import configure_document, render_markdown


ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "doc" / "软件设计" / "三轴云台激光绘图软件技术设计文档_v0.1.md"
OUTPUT = ROOT / "doc" / "软件设计" / "三轴云台激光绘图软件技术设计文档_v0.1.docx"


def set_core_properties(doc):
    props = doc.core_properties
    props.title = "三轴云台激光绘图软件技术设计文档"
    props.subject = "C# WPF 架构、设备适配、轨迹规划、缓冲执行、数据与验证方案"
    props.author = "项目组"
    props.keywords = "WPF, .NET 8, ECI3428, 三轴云台, 激光绘图, 技术设计"
    props.comments = "V0.3 实现状态对齐稿：标注实现现状并登记待决策偏差"


def build():
    if not SOURCE.exists():
        raise FileNotFoundError(SOURCE)

    doc = Document()
    configure_document(
        doc,
        header_text="三轴云台激光绘图上位机软件  |  WPF 技术设计",
    )
    set_core_properties(doc)
    render_markdown(
        doc,
        SOURCE.read_text(encoding="utf-8"),
        kicker="TECHNICAL DESIGN  /  技术方案评审稿",
        subtitle_text="C# WPF 架构、设备控制、运动规划、数据与验证基线",
    )
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    doc.save(OUTPUT)
    print(OUTPUT)


if __name__ == "__main__":
    build()
