from __future__ import annotations

import subprocess
import sys
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path
from zipfile import ZipFile

from docx import Document


ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "doc" / "软件设计" / "三轴云台激光绘图软件技术设计文档_v0.1.md"
OUTPUT = ROOT / "doc" / "软件设计" / "三轴云台激光绘图软件技术设计文档_v0.1.docx"
BUILDER = ROOT / "scripts" / "build_technical_design_doc.py"
W_NS = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
NS = {"w": W_NS}


class TechnicalDesignDocumentTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        subprocess.run([sys.executable, str(BUILDER)], cwd=ROOT, check=True)
        cls.doc = Document(OUTPUT)
        cls.full_text = "\n".join(p.text for p in cls.doc.paragraphs)
        cls.full_text += "\n" + "\n".join(
            cell.text for table in cls.doc.tables for row in table.rows for cell in row.cells
        )

    def test_expected_artifacts_exist(self):
        self.assertTrue(SOURCE.exists())
        self.assertTrue(OUTPUT.exists())
        self.assertGreater(OUTPUT.stat().st_size, 45_000)

    def test_architecture_and_selection_are_explicit(self):
        required = [
            "推荐使用 C# WPF",
            ".NET 10 LTS",
            "net10.0-windows",
            "CommunityToolkit.Mvvm",
            "Microsoft.Extensions.Hosting",
            "System.Threading.Channels",
            "SafeHandle",
            "单写者设备循环",
            "IKinematicsModel",
            "IJobCoordinator",
            "SoftwareStopCommand",
            "HardwareProbe",
        ]
        for phrase in required:
            self.assertIn(phrase, self.full_text)

    def test_product_demo_conflicts_are_resolved(self):
        required = [
            "Demo 对齐结果",
            "产品设计文档与前端 Demo 冲突时",
            "前端 Demo 的交互、字段、角色、页面和业务语义优先",
            "Dcorr=Dref+Dp",
            "U/V→X/A/B",
            "伺服自行回零",
            "程序直接使用伺服坐标",
            "a/α/d/θ₀",
            "DXF/DWG",
            "配方无开关延时",
            "软件停止非急停",
            "软限位非硬限位",
        ]
        for phrase in required:
            self.assertIn(phrase, self.full_text)

        superseded = [
            "产品安全基线优先，策略接口隔离",
            "不采用，使用 Dmeas + ΔD",
            "不允许调用自动回原",
            "P0 不承诺",
            "根据已冻结参考策略显示",
        ]
        for phrase in superseded:
            self.assertNotIn(phrase, self.full_text)

    def test_control_invariants_and_traceability_are_present(self):
        required = [
            "EffectiveCapacity <= 512",
            "511/512/513",
            "MOVE_OP",
            "状态变为 Unknown",
            "运动与激光状态未知",
            "SHA-256",
            "CON-01~05",
            "SAFE-01~08",
            "PATH-01~11",
            "NFR-01~11",
        ]
        for phrase in required:
            self.assertIn(phrase, self.full_text)

    def test_no_authoring_placeholders_or_markdown_leaks(self):
        for token in ("TODO", "TBD", "{{", "}}", "<!--", "```", "**"):
            self.assertNotIn(token, self.full_text)

    def test_document_uses_semantic_structure(self):
        styles = [p.style.name for p in self.doc.paragraphs]
        self.assertGreaterEqual(styles.count("Heading 1"), 18)
        self.assertIn("List Bullet", styles)
        self.assertIn("List Number", styles)
        self.assertGreaterEqual(len(self.doc.tables), 9)

    def test_page_and_table_geometry(self):
        section = self.doc.sections[0]
        self.assertAlmostEqual(section.page_width.inches, 8.5, places=2)
        self.assertAlmostEqual(section.page_height.inches, 11.0, places=2)
        self.assertAlmostEqual(section.left_margin.inches, 1.0, places=2)
        self.assertAlmostEqual(section.right_margin.inches, 1.0, places=2)

        attr = lambda name: f"{{{W_NS}}}{name}"
        with ZipFile(OUTPUT) as archive:
            root = ET.fromstring(archive.read("word/document.xml"))
            footer_xml = "".join(
                archive.read(name).decode("utf-8")
                for name in archive.namelist()
                if name.startswith("word/footer") and name.endswith(".xml")
            )
        self.assertIn(" PAGE ", footer_xml)
        for table in root.findall(".//w:tbl", NS):
            tbl_w = table.find("w:tblPr/w:tblW", NS)
            tbl_ind = table.find("w:tblPr/w:tblInd", NS)
            grid = [int(c.get(attr("w"))) for c in table.findall("w:tblGrid/w:gridCol", NS)]
            self.assertEqual(int(tbl_w.get(attr("w"))), 9360)
            self.assertEqual(int(tbl_ind.get(attr("w"))), 120)
            self.assertEqual(sum(grid), 9360)
            for row in table.findall("w:tr", NS):
                widths = [
                    int(cell.find("w:tcPr/w:tcW", NS).get(attr("w")))
                    for cell in row.findall("w:tc", NS)
                ]
                self.assertEqual(widths, grid)


if __name__ == "__main__":
    unittest.main()
