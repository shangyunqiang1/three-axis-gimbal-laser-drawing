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
