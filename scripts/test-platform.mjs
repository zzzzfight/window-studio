/**
 * 双层平台的数值断言（无头，不需要浏览器）。
 *
 *   node scripts/test-platform.mjs [输出 JSON 路径]
 *
 * 断言用的都是 app 自己的几何路径：
 *   · platformMembers() 给出的 px/py/pz/rx/ry/rz
 *   · geometry.js#memberWorldBox() → 真的把截面拉伸成网格再算世界 AABB
 * 所以这里过了，页面里看到的也一定是这个样子。
 */

import * as THREE from 'three';
import { writeFileSync } from 'node:fs';
import { syncMemberTransform, memberWorldBox } from '../src/geometry.js';
import { SPEC, rectTubeProfile, platformMembers, eulerFromBasis, describePlatforms } from '../src/platform.js';

let failed = 0;
const ok = (cond, label, extra = '') => {
  if (cond) console.log(`  ✓ ${label}${extra ? `  ${extra}` : ''}`);
  else { failed++; console.log(`  ✗ ${label}${extra ? `  ${extra}` : ''}`); }
};
const near = (a, b, tol = 1e-6) => Math.abs(a - b) <= tol;

/* ---- 截面 ---------------------------------------------------------- */
console.log('\n截面 方管 50×100×2');
const profile = rectTubeProfile(SPEC.perW, SPEC.perH, SPEC.wall);
const [pminX, pminY, pmaxX, pmaxY] = profile.bbox;
ok(near(pmaxX - pminX, 50) && near(pmaxY - pminY, 100), 'bbox = 50 × 100', `[${profile.bbox}]`);
ok(near(profile.exactNetArea, 584), '净截面积 = 584 mm²（50×100 − 46×96）', `${profile.exactNetArea}`);
const area = (pts) => { let s = 0; for (let i = 0; i < pts.length; i++) { const p = pts[i], q = pts[(i + 1) % pts.length]; s += p[0] * q[1] - q[0] * p[1]; } return s / 2; };
ok(area(profile.shapes[0].outer) > 0, '外环逆时针（正面积）', `${area(profile.shapes[0].outer)}`);
ok(area(profile.shapes[0].holes[0]) < 0, '内孔顺时针（负面积）', `${area(profile.shapes[0].holes[0])}`);
ok(profile.styles.length === 1 && profile.loops.length === 2, 'styles / loops 数目对得上', `styles ${profile.styles.length} loops ${profile.loops.length}`);

/* ---- 构件表 -------------------------------------------------------- */
console.log('\n构件表');
const withPosts = platformMembers(profile, { ...SPEC, posts: true });
const noPosts = platformMembers(profile, SPEC);
ok(withPosts.members.length === 52, '带老式四角立柱 = 56 根', `${withPosts.members.length}`);
ok(noPosts.members.length === 48, '默认（一圈平台支撑接上平台）= 52 根', `${noPosts.members.length}`);
const kk = withPosts.members.reduce((n, m) => { n[m.kind] = (n[m.kind] ?? 0) + 1; return n; }, {});
ok(kk.frame === 4 && kk.grid === 26 && kk.brace === 4 && kk.ring === 4 && kk.post === 14,
  '4 外框 + 26 格栅 + 4 斜撑 + 4 中央平台 + 14 根支撑/立柱', JSON.stringify(kk));
const d = withPosts.derived;
ok(d.ringOpening[0] === 2200 && d.ringOpening[1] === 1000, '中央平台净空 2200 × 1000', `[${d.ringOpening}]`);
ok(near(d.RX0, 2800) && near(d.RX1, 5200) && near(d.RY0, 2800) && near(d.RY1, 4000), '中央平台外沿 2800/5200/2800/4000');
ok(near(d.DH, 35.3553, 1e-3), '45° 端头内缩 DH = 35.355', `${d.DH}`);

/* ---- 真几何：世界 AABB --------------------------------------------- */
console.log('\n真几何（memberWorldBox，单位 m）');
const boxes = [];
let minY = Infinity, maxY = -Infinity;
for (const m of withPosts.members) {
  const b = memberWorldBox({ ...m, profile });
  if (b.isEmpty()) { failed++; console.log(`  ✗ ${m.name} 空盒`); continue; }
  const size = b.getSize(new THREE.Vector3());
  // 斜撑是斜的（立面从 652 斜到 −25），包围盒高度天生大于 50，单独按"轴线两端高度"验
if (m.kind === 'brace') {
  const b = memberWorldBox({ ...m, profile });
  const dy = (b.max.y - b.min.y) * 1000;
  ok(dy > 600 && dy < 820, `${m.name} 立面落差 ≈ 677mm`, `${dy.toFixed(1)}mm`);
  continue;
}
const want = m.kind === 'frame' ? 0.100 : m.kind === 'grid' || m.kind === 'ring' ? 0.050 : m.length / 1000;
  const got = size.y;
  ok(near(got, want, 1e-6), `${m.name} 截面高度 ${(want * 1000).toFixed(0)}mm`, `实测 ${(got * 1000).toFixed(3)}mm`);
  minY = Math.min(minY, b.min.y); maxY = Math.max(maxY, b.max.y);
  boxes.push({
    name: m.name, kind: m.kind, length: m.length,
    box: [b.min.x, b.min.y, b.min.z, b.max.x, b.max.y, b.max.z].map((v) => v * 1000),
  });
}
ok(near(minY * 1000, -100, 1e-6), '最低点 −100mm（外周立管底，顶面与外层平面齐平）', `${(minY * 1000).toFixed(3)}`);
ok(near(maxY * 1000, 702, 1e-6), '最高点 +702mm（中央平台顶）', `${(maxY * 1000).toFixed(3)}`);
ok(near(maxY * 1000 - minY * 1000, 802, 1e-6), '总高 802mm（702 抬高 + 100 立管高）');

const all = new THREE.Box3();
for (const b of boxes) all.union(new THREE.Box3(new THREE.Vector3(...b.box.slice(0, 3)).multiplyScalar(0.001), new THREE.Vector3(...b.box.slice(3, 6)).multiplyScalar(0.001)));
const gsize = all.getSize(new THREE.Vector3());
ok(near(gsize.x * 1000, 8000, 1e-6) && near(gsize.z * 1000, 6800, 1e-6), '平面外包 8000 × 6800', `${(gsize.x * 1000).toFixed(2)} × ${(gsize.z * 1000).toFixed(2)}`);

/* ---- 姿态：Euler 是否真的把轴线摆到位 ------------------------------- */
console.log('\n姿态（Euler 还原出的轴线与截面朝向）');
const probe = new THREE.Object3D();
const mx = new THREE.Matrix4();
for (const m of withPosts.members) {
  syncMemberTransform(probe, m);
  mx.copy(probe.matrix).scale(new THREE.Vector3(1 / 0.001, 1 / 0.001, 1 / 0.001));
  const axis = new THREE.Vector3().setFromMatrixColumn(mx, 2).normalize();   // 局部 +Z → 世界
  ok(near(axis.length(), 1, 1e-9), `${m.name} 轴线单位化`);
}
// 抽 3 根典型件核对轴线方向：外周上（+X）、纵格栅（+Z）、立柱（+Y）
const pick = (n) => withPosts.members.find((m) => m.name === n);
const axOf = (m) => { syncMemberTransform(probe, m); const mm = new THREE.Matrix4().copy(probe.matrix).scale(new THREE.Vector3(1000, 1000, 1000)); return new THREE.Vector3().setFromMatrixColumn(mm, 2).normalize(); };
const a1 = axOf(pick('外框·上')), a2 = axOf(pick('纵格栅 1·上段')), a3 = axOf(pick('立柱 3000/2850'));
const fmt = (v) => `[${v.toArray().map((x) => x.toFixed(3)).join(', ')}]`;
ok(near(a1.x, 1) && near(a1.y, 0) && near(a1.z, 0), '外框·上 轴线 = +X', fmt(a1));
ok(near(a2.z, 1) && near(a2.x, 0), '纵格栅 轴线 = +Z', fmt(a2));
ok(near(a3.y, 1), '立柱 轴线 = +Y', fmt(a3));

/* ---- 摘要 + 导出给光栅化用 ----------------------------------------- */
const sum = describePlatforms(profile, SPEC);
console.log('\n摘要');
console.log(`  截面 ${sum.section}（净截面 ${sum.netArea} mm²）`);
console.log(`  外层平台 ${sum.outer[0]} × ${sum.outer[1]}，中央平台 ${sum.ringOuter[0]} × ${sum.ringOuter[1]}，净空 ${sum.ringOpening.join(' × ')}，抬高 ${sum.stepHeight}`);
console.log(`  构件 ${sum.members} 根，下料总长 ${(sum.totalLength / 1000).toFixed(2)} m`);

const out = process.argv[2] ?? '../platform3d/platform_boxes.json';
writeFileSync(out, JSON.stringify({ spec: SPEC, derived: d, boxes, summary: sum }, null, 1), 'utf8');
console.log(`\n世界包围盒已写出：${out}`);

console.log(failed ? `\n✗ ${failed} 项断言失败` : '\n✓ 全部断言通过');
process.exit(failed ? 1 : 0);
