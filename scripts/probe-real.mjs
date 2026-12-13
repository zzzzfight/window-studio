// 探查：真实 DWG 转出的 DXF 到底能不能提出可用轮廓
// 用法: node scripts/probe-real.mjs [dxf路径]
import fs from 'node:fs';
import { extractProfile, formatLength } from '../src/dxf.js';

const file = process.argv[2] || 'samples/85门下槛.dxf';
const text = fs.readFileSync(file, 'utf8');
console.log(`文件: ${file}  (${text.length} 字符)`);

const p = extractProfile(text, {});
const [minX, minY, maxX, maxY] = p.bbox;
console.log(`单位: units=${p.units} unitScale=${p.unitScale}`);
console.log(
  `bbox: [${minX.toFixed(2)}, ${minY.toFixed(2)}] -> [${maxX.toFixed(2)}, ${maxY.toFixed(2)}]`
);
console.log(`bbox 尺寸: W=${formatLength(maxX - minX)}  H=${formatLength(maxY - minY)}`);
console.log(`loops=${p.loops.length}  shapes=${p.shapes.length}`);

const span = (pts) => {
  const xs = pts.map((q) => q.x);
  const ys = pts.map((q) => q.y);
  return [
    Math.max(...xs) - Math.min(...xs),
    Math.max(...ys) - Math.min(...ys),
    Math.min(...xs),
    Math.min(...ys),
  ];
};

for (const [i, s] of p.shapes.slice(0, 25).entries()) {
  const [w, h, ox, oy] = span(s.outer);
  console.log(
    `  shape[${i}] 外轮廓点数=${s.outer.length} 洞=${s.holes.length} ` +
      `外框=${formatLength(w)}x${formatLength(h)} @(${ox.toFixed(1)},${oy.toFixed(1)}) area=${s.area.toFixed(1)}`
  );
  for (const [j, hole] of s.holes.slice(0, 8).entries()) {
    const [hw, hh, hx, hy] = span(hole);
    console.log(
      `      洞[${j}] 点数=${hole.length} ${formatLength(hw)}x${formatLength(hh)} @(${hx.toFixed(1)},${hy.toFixed(1)})`
    );
  }
}
console.log('stats:', JSON.stringify(p.stats));
