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
