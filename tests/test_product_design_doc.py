from __future__ import annotations

import subprocess
import sys
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path
from zipfile import ZipFile

from docx import Document


ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "doc" / "软件设计" / "三轴云台激光绘图软件功能与产品设计文档_v0.1.md"
OUTPUT = ROOT / "doc" / "软件设计" / "三轴云台激光绘图软件功能与产品设计文档_v0.1.docx"
BUILDER = ROOT / "scripts" / "build_product_design_doc.py"
W_NS = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
NS = {"w": W_NS}


class ProductDesignDocumentTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        subprocess.run([sys.executable, str(BUILDER)], cwd=ROOT, check=True)
        cls.doc = Document(OUTPUT)
        cls.full_text = "\n".join(p.text for p in cls.doc.paragraphs)
        cls.full_text += "\n" + "\n".join(
            cell.text for table in cls.doc.tables for row in table.rows for cell in row.cells
        )
        cls.current_source = SOURCE.read_text(encoding="utf-8").split("**变更记录**", 1)[0]

    def test_expected_artifacts_exist(self):
        self.assertTrue(SOURCE.exists())
        self.assertTrue(OUTPUT.exists())
        self.assertGreater(OUTPUT.stat().st_size, 50_000)

    def test_required_sections_and_decisions_are_present(self):
        required = [
            "产品状态机与启动预检",
            "信息架构与页面设计",
            "纸面与打印区域设置",
            "轨迹规划与小线段前瞻",
            "X/A/B 映射与小线段逼近原则",
            "伺服回零与直接坐标原则",
            "TTL 输出实现（首版采用 MOVE_OP）",
            "验收方案与追溯",
            "版本规划",
            "待确认决策清单",
            "纸面二维坐标 U/V",
            "X 直线轴",
            "A 转轴",
            "B 转轴",
            "操作员输入的纸面距离",
            "S=min(W/Wc, H/Hc)",
            "MOVE_OP",
            "V0.1-r5",
            "运动缓冲硬容量为 512 项",
            "完整缓冲块",
            "回零由伺服本身完成",
            "最终交付不增加硬件急停",
            "软件停止，非急停",
            "Dcorr=Dref+Dp",
            "Xc",
            "ΔZ",
            "DXF/DWG",
            "a/α/d/θ₀",
            "原点 IN",
            "正硬限位 IN",
            "负硬限位 IN",
            "报警 IN",
            "ZAux_Direct_GetRemain_LineBuffer",
            "工程模式轴调试标准流程",
            "设备与轴调试页",
            "轴状态、设置、伺服回零与动作",
            "Demo2-综合运动",
            "ZAux_Direct_GetAxisStatus",
            "ZAux_Direct_GetMtype",
            "ZAux_Direct_GetVpSpeed",
            "ZAux_Direct_GetMspeed",
            "ZAux_Direct_Single_Vmove",
            "ZAux_Direct_Single_Cancel",
            "ZAux_Direct_Single_Datum",
            "不能由 UI 直接调用 DLL",
            "状态超过 1 s 未更新时标为未知",
        ]
        for phrase in required:
            self.assertIn(phrase, self.full_text)

    def test_requirement_traceability_ids_are_present(self):
        ids = [
            "CON-01",
            "SAFE-01",
            "SAFE-08",
            "AXIS-01",
            "AXIS-12",
            "GEO-01",
            "ART-01",
            "PATH-01",
            "PATH-10",
            "PATH-11",
            "JOB-01",
            "PAR-01",
            "DATA-01",
            "DEMO-01",
            "NFR-01",
            "NFR-11",
            "ACC-01",
        ]
        for requirement_id in ids:
            self.assertIn(requirement_id, self.full_text)

    def test_confirmed_motion_model_has_no_superseded_assumptions(self):
        superseded = [
            "绘图平面坐标 Xd/Yd",
            "直线轴 L",
            "至少四点标定",
            "标定档案",
            "测距接口",
            "受控低功率",
            "仅 TTL 开/关，还是需要 PWM",
            "急停释放",
            "硬件急停后",
            "急停锁定",
            "异常退出后的激光默认状态为关闭",
            "ACC-03 回零与点动",
            "跑通安全闭环和核心链路",
            "是否增设硬件急停",
            "是否增加能直接关光的硬件急停",
            "安全块",
            "安全门",
            "总安全状态",
            "安全重启点",
            "从安全点恢复",
            "回到安全位",
            "D=Dmeas+ΔD",
            "Xc/ΔV",
            "DXF+SVG",
            "P0 仅启用通过验收的 DXF",
        ]
        for phrase in superseded:
            self.assertNotIn(phrase, self.current_source)

        self.assertIn("所有绘制与空移几何，包括长直线", self.full_text)
        self.assertIn("ZAux_Direct_MoveOp", self.full_text)
        self.assertIn("运动缓冲", self.full_text)
        self.assertIn("三轴均为 EtherCAT 伺服", self.full_text)
        self.assertIn("程序直接使用伺服坐标", self.full_text)
        self.assertIn("原点/正负限位/报警输入", self.full_text)
        self.assertIn("状态未知", self.full_text)

    def test_no_authoring_placeholders_or_markdown_leaks(self):
        for token in ("TODO", "TBD", "{{", "}}", "<!--", "**"):
            self.assertNotIn(token, self.full_text)

    def test_document_uses_semantic_structure(self):
        styles = [p.style.name for p in self.doc.paragraphs]
        self.assertGreaterEqual(styles.count("Heading 1"), 15)
        self.assertIn("List Bullet", styles)
        self.assertIn("List Number", styles)
        self.assertGreaterEqual(len(self.doc.tables), 20)

    def test_page_geometry_and_table_geometry(self):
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
        tables = root.findall(".//w:tbl", NS)
        self.assertEqual(len(tables), len(self.doc.tables))
        for table in tables:
            tbl_w = table.find("w:tblPr/w:tblW", NS)
            tbl_ind = table.find("w:tblPr/w:tblInd", NS)
            grid = [int(c.get(attr("w"))) for c in table.findall("w:tblGrid/w:gridCol", NS)]
            self.assertIsNotNone(tbl_w)
            self.assertEqual(tbl_w.get(attr("type")), "dxa")
            self.assertEqual(int(tbl_w.get(attr("w"))), 9360)
            self.assertIsNotNone(tbl_ind)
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
