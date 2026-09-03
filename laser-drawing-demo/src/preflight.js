export function validatePaperSetup(paperDistance, paper) {
  const errors = [];
  const distance = Number(paperDistance);
  const width = Number(paper.w);
  const height = Number(paper.h);
  const centerX = Number(paper.xc);
  const offsetZ = Number(paper.dz);

  if (!Number.isFinite(distance) || distance < 500 || distance > 2000) errors.push("纸面距离需在 500–2000 mm 范围内");
  if (!Number.isFinite(width) || width <= 0) errors.push("W（宽度）必须大于 0");
  if (!Number.isFinite(height) || height <= 0) errors.push("H（高度）必须大于 0");
  if (!Number.isFinite(centerX) || centerX < -500 || centerX > 500) errors.push("Xc（中心 X）需在 X 轴软限位内");
  if (Number.isFinite(width) && Number.isFinite(centerX) && (centerX - width / 2 < -500 || centerX + width / 2 > 500)) errors.push("打印区域宽度超出 X 轴软限位");
  if (!Number.isFinite(offsetZ)) errors.push("ΔZ（上下偏移）必须为有效数字");
  return errors;
}
