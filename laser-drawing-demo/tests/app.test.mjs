import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import test from "node:test";

const source = await readFile(new URL("../src/App.jsx", import.meta.url), "utf8");

test("implements the three product roles", () => {
  for (const role of ["演示操作员", "设备工程师", "维护管理员"]) {
    assert.match(source, new RegExp(role));
  }
});

test("keeps the documented paper parameter semantics and stop boundary", () => {
  assert.match(source, /ΔV（上下偏移）/);
  assert.match(source, /软件停止（非急停）/);
  assert.match(source, /不能替代急停或安全停止/);
});

test("keeps the operator's guided core path interactive", () => {
  for (const action of ["选择图案", "纸面设置", "进入预检", "开始本次演示"]) {
    assert.match(source, new RegExp(action));
  }
});

test("uses the servo coordinate model requested for axis status", () => {
  assert.match(source, /<span>坐标<\/span>/);
  assert.doesNotMatch(source, /绝对位置|逻辑坐标/);
  assert.match(source, /回零由伺服本身完成/);
  assert.match(source, /不做坐标转换/);
});

test("supports manual zeroing, soft limits, and selectable laser output", () => {
  for (const copy of ["JOG−", "JOG+", "点动速度", "点动最大距离", "零点值", "软限位", "激光控制"]) {
    assert.match(source, new RegExp(copy));
  }
  assert.match(source, /Array\.from\(\{ length: 8 \}/);
  assert.doesNotMatch(source, /TTL 输出|TTL 延时/);
});

test("maps Demo2 axis status content without copying its interface", () => {
  for (const copy of ["运动状态", "运动类型", "命令速度", "反馈速度", "原点输入", "正限位输入", "负限位输入", "报警输入"]) {
    assert.match(source, new RegExp(copy));
  }
  assert.match(source, /状态字段参考 Demo2-综合运动/);
  assert.doesNotMatch(source, /命令坐标|反馈坐标/);
});

test("includes the controller axis settings represented by Demo2", () => {
  for (const setting of ["轴类型", "脉冲模式", "脉冲当量", "轴速度", "轴加速度", "轴减速度", "S 曲线时间", "快减减速度", "原点 IN", "正硬限位 IN", "负硬限位 IN", "报警 IN"]) {
    assert.match(source, new RegExp(setting));
  }
  assert.match(source, /应用当前轴设置/);
});

test("models servo-native homing controls and keeps coordinate conversion out", () => {
  for (const action of ["伺服回零", "回零模式", "回零高速", "回零低速", "开始伺服回零", "停止回零", "清除伺服报警"]) {
    assert.match(source, new RegExp(action));
  }
  assert.match(source, /页面只下发回零或停止指令并读取结果/);
  assert.match(source, /不设置坐标，也不做任何坐标转换/);
  assert.doesNotMatch(source, /坐标清零/);
});
