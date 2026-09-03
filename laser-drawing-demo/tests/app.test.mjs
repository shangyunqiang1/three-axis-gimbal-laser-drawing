import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";
import { validatePaperSetup } from "../src/preflight.js";

const source = await readFile(new URL("../src/App.jsx", import.meta.url), "utf8");

test("implements the three product roles", () => {
  for (const role of ["演示操作员", "设备工程师", "维护管理员"]) {
    assert.match(source, new RegExp(role));
  }
});

test("keeps the documented paper parameter semantics and stop boundary", () => {
  assert.match(source, /纸面距离/);
  assert.doesNotMatch(source, />Dmeas\s/);
  assert.match(source, /ΔZ（上下偏移）/);
  assert.doesNotMatch(source, /D（计算值）|ΔV（上下偏移）/);
  assert.match(source, /软件停止（非急停）/);
  assert.match(source, /不能替代急停或安全停止/);
});

test("keeps the operator's guided core path interactive", () => {
  for (const action of ["选择图案", "纸面设置", "进入预检", "开始本次演示"]) {
    assert.match(source, new RegExp(action));
  }
  assert.doesNotMatch(source, /纸面坐标 U \/ V/);
});

test("shows all operator pattern sources and frontend import controls", () => {
  for (const sourceLabel of ["内置图案", "自定义图案", "导入 CAD 图", "选择 CAD 文件"]) {
    assert.match(source, new RegExp(sourceLabel));
  }
  assert.doesNotMatch(source, /自定义图像|选择图像文件/);
  assert.match(source, /type="file"/);
  assert.match(source, /\.dxf,\.dwg/);
});

test("uses the servo coordinate model requested for axis status", () => {
  assert.match(source, /<span>坐标<\/span>/);
  assert.doesNotMatch(source, /绝对位置|逻辑坐标/);
  assert.match(source, /回零由伺服本身完成/);
  assert.match(source, /不做坐标转换/);
});

test("supports manual actions, soft limits, and selectable laser output", () => {
  for (const copy of ["手动动作", "JOG−", "JOG+", "点动速度", "点动最大距离", "软限位", "激光控制"]) {
    assert.match(source, new RegExp(copy));
  }
  assert.match(source, /Array\.from\(\{ length: 8 \}/);
  assert.doesNotMatch(source, /手动标零|刻度对齐，标定为设定零点|TTL 输出|TTL 延时/);
});

test("shows controller axis status content without leaking reference-project copy", () => {
  for (const copy of ["运动状态", "运动类型", "命令速度", "反馈速度", "原点输入", "正限位输入", "负限位输入", "报警输入"]) {
    assert.match(source, new RegExp(copy));
  }
  assert.doesNotMatch(source, /Demo2|命令坐标|反馈坐标/);
});

test("includes the requested EtherCAT axis settings", () => {
  for (const setting of ["伺服类型", "EtherCAT", "脉冲当量", "轴速度", "轴加速度", "轴减速度", "S 曲线时间", "快减减速度", "原点 IN", "正硬限位 IN", "负硬限位 IN", "报警 IN"]) {
    assert.match(source, new RegExp(setting));
  }
  assert.doesNotMatch(source, /脉冲模式|脉冲轴（1）|虚拟轴（0）/);
  assert.match(source, /应用当前轴设置/);
});

test("models servo-native homing controls and keeps coordinate conversion out", () => {
  for (const action of ["伺服回零", "回零模式", "回零高速", "回零低速", "开始伺服回零", "停止回零", "清除伺服报警"]) {
    assert.match(source, new RegExp(action));
  }
  const servoHomeSource = source.slice(source.indexOf("function ServoHome"), source.indexOf("function ManualAction"));
  const manualActionSource = source.slice(source.indexOf("function ManualAction"), source.indexOf("function SoftLimits"));
  assert.match(servoHomeSource, /零点值/);
  assert.doesNotMatch(servoHomeSource, /输入有效状态/);
  assert.doesNotMatch(manualActionSource, /零点值/);
  assert.match(source, /零点值作为伺服回零参数设置/);
  assert.match(source, /程序只下发指令并读取结果，不做坐标转换/);
  assert.doesNotMatch(source, /坐标清零/);
});

test("removes the laser switch delay from the process recipe", () => {
  assert.doesNotMatch(source, /激光开关延时/);
});

test("adds mechanism calibration with DH and paper-distance correction", () => {
  for (const copy of ["机构标定", "DH 结构参数", "关节 1（X）", "a（mm）", "α（°）", "d（mm）", "θ₀（°）", "纸面距离修正", "基准纸面距离", "实测纸面距离", "距离修正量", "应用机构标定"]) {
    assert.match(source, new RegExp(copy));
  }
  assert.match(source, /基准纸面距离 \+ 实测纸面距离/);
  assert.match(source, /Number\(referenceDistance\) \+ Number\(paperDistance\)/);
  assert.match(source, /MechanismCalibration setMessage=\{setMessage\} paperDistance=\{paperDistance\} setPaperDistance=\{setPaperDistance\}/);
});

test("validates paper setup before the demo can start", () => {
  assert.deepEqual(validatePaperSetup("1000", { w: "800", h: "600", xc: "0", dz: "0" }), []);
  assert.match(validatePaperSetup("400", { w: "800", h: "600", xc: "0", dz: "0" }).join("\n"), /500–2000/);
  assert.match(validatePaperSetup("1000", { w: "1200", h: "600", xc: "0", dz: "0" }).join("\n"), /打印区域宽度超出 X 轴软限位/);
  assert.match(validatePaperSetup("1000", { w: "800", h: "0", xc: "0", dz: "not-a-number" }).join("\n"), /H（高度）必须大于 0/);
  assert.match(validatePaperSetup("1000", { w: "800", h: "600", xc: "0", dz: "not-a-number" }).join("\n"), /ΔZ（上下偏移）必须为有效数字/);
});
