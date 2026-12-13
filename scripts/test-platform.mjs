/**
 * 双层平台的数值断言（无头，不需要浏览器）。
 *
 *   node scripts/test-platform.mjs [输出 JSON 路径]
 *
 * 断言用的都是 app 自己的几何路径：
 *   · platformMembers() 给出的 px/py/pz/rx/ry/rz/cut
 *   · geometry.js#memberWorldBox() → 真的把截面拉伸成网格再算世界 AABB
 * 所以这里过了，页面里看到的也一定是这个样子。
 *
 * 本轮（2026-12-13 用户口述 + 节点大样）改动的四条规则都在这里钉死：
 *   1. 中央平台 100 × 150，下边沿 = ringBottom（SPEC 里为 500 = 下层底面 −100 + 底面差 600）
 *   2. 斜撑下边沿：外框内角 (50,50,0) → 中央平台外角，两下边沿对齐
 *   3. 斜撑外端伸进外框、在「过外框外角的竖直平分面」上切一刀（cut）
 *   4. 中央平台四角 45° 拼角（组角焊接）：两端各一整面斜切，斜面沿对角线从外沿倒向内沿
 *
 * 下面用的解析值全部由 SPEC 独立推出，不是抄 platform.js 的中间量。
 */

import * as THREE from 'three';
import { writeFileSync } from 'node:fs';
import { syncMemberTransform, memberWorldBox, extrudeShape } from '../src/geometry.js';
import { SPEC, rectTubeProfile, platformMembers, eulerFromBasis, describePlatforms } from '../src/platform.js';

let failed = 0;
const ok = (cond, label, extra = '') => {
  if (cond) console.log(`  ✓ ${label}${extra ? `  ${extra}` : ''}`);
  else { failed++; console.log(`  ✗ ${label}${extra ? `  ${extra}` : ''}`); }
};
const near = (a, b, tol = 1e-6) => Math.abs(a - b) <= tol;
const area = (pts) => { let s = 0; for (let i = 0; i < pts.length; i++) { const p = pts[i], q = pts[(i + 1) % pts.length]; s += p[0] * q[1] - q[0] * p[1]; } return s / 2; };

/* ---- 两种截面 ------------------------------------------------------ */
console.log('\n截面');
const base = rectTubeProfile(SPEC.perW, SPEC.perH, SPEC.wall);
const ring = rectTubeProfile(SPEC.ringSecW, SPEC.ringSecH, SPEC.wall);
ok(near(base.bbox[2] - base.bbox[0], 50) && near(base.bbox[3] - base.bbox[1], 100), '基础断面 bbox = 50 × 100', `[${base.bbox}]`);
ok(near(base.exactNetArea, 584), '基础断面净截面积 = 584 mm²（50×100 − 46×96）', `${base.exactNetArea}`);
ok(near(ring.bbox[2] - ring.bbox[0], 100) && near(ring.bbox[3] - ring.bbox[1], 150), '中央平台断面 bbox = 100 × 150', `[${ring.bbox}]`);
ok(near(ring.exactNetArea, 984), '中央平台净截面积 = 984 mm²（100×150 − 96×146）', `${ring.exactNetArea}`);
for (const [nm, p] of [['50×100', base], ['100×150', ring]]) {
  ok(area(p.shapes[0].outer) > 0, `${nm} 外环逆时针（正面积）`, `${area(p.shapes[0].outer)}`);
  ok(area(p.shapes[0].holes[0]) < 0, `${nm} 内孔顺时针（负面积）`, `${area(p.shapes[0].holes[0])}`);
  ok(p.styles.length === 1 && p.loops.length === 2, `${nm} styles / loops 对得上`, `styles ${p.styles.length} loops ${p.loops.length}`);
}

/* ---- 构件表 -------------------------------------------------------- */
console.log('\n构件表');
const withPosts = platformMembers({ ...SPEC, posts: true });
const std = platformMembers(SPEC);
ok(withPosts.members.length === 52, '带老式四角立柱 = 52 根', `${withPosts.members.length}`);
ok(std.members.length === 48, '默认（一圈平台支撑接上平台）= 48 根', `${std.members.length}`);
const kk = withPosts.members.reduce((n, m) => { n[m.kind] = (n[m.kind] ?? 0) + 1; return n; }, {});
ok(kk.frame === 4 && kk.grid === 26 && kk.brace === 4 && kk.ring === 4 && kk.post === 14,
  '4 外框 + 26 格栅 + 4 斜撑 + 4 中央平台 + 14 根支撑/立柱', JSON.stringify(kk));
const d = withPosts.derived;
ok(d.ringOpening[0] === 2200 && d.ringOpening[1] === 1000, '中央平台净空 2200 × 1000', `[${d.ringOpening}]`);
ok(near(d.RX0, 2800) && near(d.RX1, 5200) && near(d.RY0, 2800) && near(d.RY1, 4000), '中央平台外沿 2800/5200/2800/4000');
ok(near(d.DH, 35.3553, 1e-3), '斜撑平面投影边线偏移 DH = (50/2)·√2 = 35.355', `${d.DH}`);
ok(near(d.ringBottom, SPEC.ringBottom) && near(d.ringTop, SPEC.ringBottom + SPEC.ringSecH), `中央平台 下边沿 ${SPEC.ringBottom} / 上边沿 ${SPEC.ringBottom + SPEC.ringSecH}`, `${d.ringBottom} / ${d.ringTop}`);

/* ---- 斜撑：三条独立推出来的解析值 ----------------------------------- */
console.log('\n斜撑（节点大样）');
const A = SPEC.braceH / 2;                       // 50  截面半高（斜立面内）
const run = Math.hypot(2800 - 50, 2800 - 50);    // 3889.09 平面投影
const alpha = Math.atan2(SPEC.ringBottom, run);  // 10.2308° 下边沿仰角
const sinA = Math.sin(alpha), cosA = Math.cos(alpha), tanA = Math.tan(alpha);
const sIn = run - A * sinA;                      // 轴线内端平面坐标（下边沿正好压住平台外角）
const sOut = -SPEC.perW * Math.SQRT2;            // 轴线外端交「过外框外角的竖直平分面」（外角距内角 √2·50 = 70.711）
const yAxis = (s) => tanA * (s + A * sinA) + A * cosA;
const pt = (s) => [50 + s / Math.SQRT2, yAxis(s), 50 + s / Math.SQRT2];
const pIn = pt(sIn), pOut = pt(sOut);
const Lexp = Math.hypot(pOut[0] - pIn[0], pOut[1] - pIn[1], pOut[2] - pIn[2]);
ok(near(pOut[0], 0, 1e-6) && near(pOut[2], 0, 1e-6), '外端轴线正好落在平面角点 (0,0) 上方', `x ${pOut[0].toFixed(3)} z ${pOut[2].toFixed(3)}`);
ok(near(pIn[0] + A * sinA / Math.SQRT2, 2800, 1e-6), '内端下边沿压住平台外角 (2800,2800,ringBottom)');
ok(near(yAxis(sIn) - A * cosA, SPEC.ringBottom, 1e-9), '内端下边沿高度 = ringBottom（与平台下边沿对齐）', `${(yAxis(sIn) - A * cosA).toFixed(3)}`);
for (const m of withPosts.members.filter((x) => x.kind === 'brace')) {
  ok(near(m.length, Lexp, 0.01), `${m.name} 长度 = ${Lexp.toFixed(2)}mm`, `${m.length.toFixed(2)}`);
  ok(m.cut && near(m.cut.angle, THREE.MathUtils.radToDeg(alpha), 0.01) && near(m.cut.dir, 90, 0.01),
    `${m.name} 外端切角 ≈ ${THREE.MathUtils.radToDeg(alpha).toFixed(2)}° / dir 90°`, m.cut ? `${m.cut.angle.toFixed(2)} / ${m.cut.dir.toFixed(2)}` : '无 cut');
}

/* ---- 真几何：世界 AABB --------------------------------------------- */
console.log('\n真几何（memberWorldBox，单位 m）');
const boxes = [];
let minY = Infinity, maxY = -Infinity;
for (const m of withPosts.members) {
  const b = memberWorldBox(m);
  if (b.isEmpty()) { failed++; console.log(`  ✗ ${m.name} 空盒`); continue; }
  const size = b.getSize(new THREE.Vector3());
  if (m.kind === 'brace') {
    const dy = (b.max.y - b.min.y) * 1000;
    const low = b.min.y * 1000;
    // 外端底边落在竖直切面上 ⇒ 最低点 = pOut.y − 50·cos α ≈ −11.16
    ok(near(low, pOut[1] - A * cosA, 0.02), `${m.name} 最低点 = 外端切面底边 ≈ ${(pOut[1] - A * cosA).toFixed(2)}mm`, `${low.toFixed(2)}mm`);
    ok(dy > 600 && dy < 620, `${m.name} 立面落差 ≈ 607.5mm`, `${dy.toFixed(1)}mm`);
    minY = Math.min(minY, b.min.y); maxY = Math.max(maxY, b.max.y);
    boxes.push({ name: m.name, kind: m.kind, length: m.length, cut: m.cut, box: [b.min.x, b.min.y, b.min.z, b.max.x, b.max.y, b.max.z].map((v) => v * 1000) });
    continue;
  }
  const want = m.kind === 'frame' ? 0.100 : m.kind === 'grid' ? 0.050 : m.kind === 'ring' ? 0.150 : m.length / 1000;
  const got = size.y;
  ok(near(got, want, 1e-6), `${m.name} 截面高度 ${(want * 1000).toFixed(0)}mm`, `实测 ${(got * 1000).toFixed(3)}mm`);
  minY = Math.min(minY, b.min.y); maxY = Math.max(maxY, b.max.y);
  boxes.push({ name: m.name, kind: m.kind, length: m.length, box: [b.min.x, b.min.y, b.min.z, b.max.x, b.max.y, b.max.z].map((v) => v * 1000) });
}
ok(near(minY * 1000, -100, 1e-6), '最低点 −100mm（外周立管底，顶面与外层平面齐平）', `${(minY * 1000).toFixed(3)}`);
ok(near(maxY * 1000, SPEC.ringBottom + SPEC.ringSecH, 1e-6), '最高点 = ringBottom + 断面 150', `${(maxY * 1000).toFixed(3)}`);
ok(near(maxY * 1000 - minY * 1000, SPEC.ringBottom + SPEC.ringSecH + 100, 1e-6), '总高 = 平台顶 + 100（下层底面 −100）');
// 中央平台：下边沿 ringBottom / 上边沿 ringBottom + 150，外包 2400 × 1200
const ringBox = new THREE.Box3();
for (const b of boxes.filter((x) => x.kind === 'ring')) ringBox.union(new THREE.Box3(new THREE.Vector3(...b.box.slice(0, 3)).multiplyScalar(0.001), new THREE.Vector3(...b.box.slice(3, 6)).multiplyScalar(0.001)));
const rs = ringBox.getSize(new THREE.Vector3());
ok(near(ringBox.min.y * 1000, SPEC.ringBottom, 1e-6) && near(ringBox.max.y * 1000, SPEC.ringBottom + SPEC.ringSecH, 1e-6), '中央平台断面 y ∈ [下边沿, 上边沿]', `[${(ringBox.min.y * 1000).toFixed(1)}, ${(ringBox.max.y * 1000).toFixed(1)}]`);
ok(near(rs.x * 1000, 2400, 1e-6) && near(rs.z * 1000, 1200, 1e-6), '中央平台外包 2400 × 1200', `${(rs.x * 1000).toFixed(1)} × ${(rs.z * 1000).toFixed(1)}`);

/* ---- 中央平台 45° 拼角：整面斜切，料不得越过对角线 ---------------------- */
console.log('\n中央平台 45° 拼角（真网格顶点）');
const worldVerts = (m) => {
  const shape = m.profile.shapes[0];
  const geo = extrudeShape(shape, m.profile, m.length, m.cut ?? null, m.cutBot ?? null);
  const pos = geo.attributes.position;
  const o = new THREE.Object3D();
  syncMemberTransform(o, m);
  o.updateMatrix();
  const out = [];
  for (let i = 0; i < pos.count; i++) {
    const v = new THREE.Vector3(pos.getX(i), pos.getY(i), pos.getZ(i)).applyMatrix4(o.matrix);
    out.push([v.x * 1000, v.y * 1000, v.z * 1000]);          // mm
  }
  return out;
};
const ringCentre = [(d.RX0 + d.RX1) / 2, (d.RY0 + d.RY1) / 2];
for (const m of std.members.filter((x) => x.kind === 'ring')) {
  const vs = worldVerts(m);
  const xs = vs.map((v) => v[0]), zs = vs.map((v) => v[2]);
  const spanX = Math.max(...xs) - Math.min(...xs), spanZ = Math.max(...zs) - Math.min(...zs);
  const horiz = spanX > spanZ;                               // 横杆：轴线沿 X，平面内宽度在 z 一侧
  const along = horiz ? xs : zs;
  const perp = horiz ? zs : xs;
  const endLo = Math.min(...along), endHi = Math.max(...along);
  const pLo = Math.min(...perp), pHi = Math.max(...perp);
  const cIdx = horiz ? 1 : 0;                                // 平台中心在 perp 方向上的坐标
  const perpOut = (Math.abs(pHi - ringCentre[cIdx]) > Math.abs(pLo - ringCentre[cIdx])) ? pHi : pLo;
  const distToEnds = (a) => Math.min(Math.abs(a - endLo), Math.abs(a - endHi));
  let worst = -Infinity, worstAt = null;
  for (const v of vs) {
    const dd = Math.abs((horiz ? v[2] : v[0]) - perpOut);           // 到外沿的距离
    const aa = distToEnds(horiz ? v[0] : v[2]);                      // 到本构件端头轴线的距离
    if (dd - aa > worst) { worst = dd - aa; worstAt = v; }
  }
  ok(worst <= 0.05, `${m.name} 45° 拼角：料不越对角线（d ≤ a）`, `max(d−a)=${worst.toFixed(3)}mm`);
  ok(worst >= -0.05, `${m.name} 拼角斜面真的切到了内沿（边界被取到）`, `max(d−a)=${worst.toFixed(3)}mm`);
}
// 拼角必须两端都切：抽下沿那根，检查两端都有 45° 斜面
{
  const m = std.members.find((x) => x.name === '中央平台·下沿');
  const vs = worldVerts(m);
  const zs = vs.map((v) => v[2]);
  const perpOut = Math.max(...zs);
  for (const [tag, end] of [['左端', Math.min(...vs.map((v) => v[0]))], ['右端', Math.max(...vs.map((v) => v[0]))]]) {
    const inner = vs.filter((v) => Math.abs(v[2] - (perpOut - 100)) < 0.05 && Math.abs(v[0] - end) < 100.05);
    ok(inner.length > 0, `中央平台·下沿 ${tag}：内沿已经缩进 100（45° 让料）`, `内沿最靠端头 ${Math.min(...inner.map((v) => Math.abs(v[0] - end))).toFixed(2)}mm`);
  }
}
// 拼角要严丝合缝：下料长按「外包尺寸」取（= 轴线长 + 截面宽），四角两条对角线端点必须重合
{
  const RW = SPEC.ringSecW;
  const corners = [
    { o: [d.RX0, d.RY0], i: [d.RX0 + RW, d.RY0 + RW] },
    { o: [d.RX1, d.RY0], i: [d.RX1 - RW, d.RY0 + RW] },
    { o: [d.RX1, d.RY1], i: [d.RX1 - RW, d.RY1 - RW] },
    { o: [d.RX0, d.RY1], i: [d.RX0 + RW, d.RY1 - RW] },
  ];
  const ringMembers = std.members.filter((x) => x.kind === 'ring');
  const hasPt = (m, p, tol = 0.05) => worldVerts(m).some((v) => Math.abs(v[0] - p[0]) < tol && Math.abs(v[2] - p[1]) < tol);
  for (const c of corners) {
    const a = ringMembers.filter((m) => hasPt(m, c.o));
    const b = ringMembers.filter((m) => hasPt(m, c.i));
    ok(a.length === 2 && b.length === 2, `角 (${c.o})→(${c.i})：两根都取到对角线两端（没有 50×50 缺角）`,
      `外角 ${a.map((m) => m.name.replace('中央平台·', '')).join('+') || '无'} / 内角 ${b.map((m) => m.name.replace('中央平台·', '')).join('+') || '无'}`);
    ok(a.map((m) => m.name).sort().join() === b.map((m) => m.name).sort().join(), `角 (${c.o})：外角与内角是同一对构件（对角线重合）`);
  }
  for (const m of ringMembers) {
    const vs = worldVerts(m);
    const xs = vs.map((v) => v[0]), zs = vs.map((v) => v[2]);
    const horiz = (Math.max(...xs) - Math.min(...xs)) > (Math.max(...zs) - Math.min(...zs));
    const lo = horiz ? Math.min(...xs) : Math.min(...zs), hi = horiz ? Math.max(...xs) : Math.max(...zs);
    const wLo = horiz ? d.RX0 : d.RY0, wHi = horiz ? d.RX1 : d.RY1;
    ok(near(lo, wLo, 0.05) && near(hi, wHi, 0.05), `${m.name} 下料长 = 外包那一维（${wLo}→${wHi}），实测 ${lo.toFixed(1)}→${hi.toFixed(1)}`);
  }
}
// 格栅端头收在斜撑平面投影边线上：纵格栅 1·上段 = 1000 − DH − 50
const g1 = withPosts.members.find((m) => m.name === '纵格栅 1·上段');
ok(near(g1.length, 1000 - d.DH - 50, 1e-6), `纵格栅 1·上段长度 = 1000 − DH − 50 = ${(1000 - d.DH - 50).toFixed(3)}`, `${g1.length.toFixed(3)}`);

const all = new THREE.Box3();
for (const b of boxes) all.union(new THREE.Box3(new THREE.Vector3(...b.box.slice(0, 3)).multiplyScalar(0.001), new THREE.Vector3(...b.box.slice(3, 6)).multiplyScalar(0.001)));
const gsize = all.getSize(new THREE.Vector3());
// 单平面切不出真正的"角部切口"：斜撑外端在那块竖直平分面上被切掉后，仍有一小段
// （半个端面）越过外框的两个外表面，所以整体外包比 8000 × 6800 大 ~24mm/侧。
// 外框自身仍是 8000 × 6800 —— 单独把 4 根外框并起来验一次。
const frameBox = new THREE.Box3();
for (const b of boxes.filter((x) => x.kind === 'frame')) {
  frameBox.union(new THREE.Box3(new THREE.Vector3(...b.box.slice(0, 3)).multiplyScalar(0.001), new THREE.Vector3(...b.box.slice(3, 6)).multiplyScalar(0.001)));
}
const fs = frameBox.getSize(new THREE.Vector3());
ok(near(fs.x * 1000, 8000, 1e-6) && near(fs.z * 1000, 6800, 1e-6), '四根外框自身 = 8000 × 6800', `${(fs.x * 1000).toFixed(2)} × ${(fs.z * 1000).toFixed(2)}`);
ok(near(frameBox.min.y * 1000, -100, 1e-6) && near(frameBox.max.y * 1000, 0, 1e-6), '外框 y ∈ [−100, 0]', `[${(frameBox.min.y * 1000).toFixed(1)}, ${(frameBox.max.y * 1000).toFixed(1)}]`);
ok(near(gsize.x * 1000, 8044.37, 0.5) && near(gsize.z * 1000, 6844.37, 0.5), '整体外包 8044.37 × 6844.37（斜撑切角处越出 ~22mm/侧）', `${(gsize.x * 1000).toFixed(2)} × ${(gsize.z * 1000).toFixed(2)}`);
ok(near(gsize.x * 1000 - 8000, gsize.z * 1000 - 6800, 1e-6), '越出量 x/z 相同（四个角对称）', `${(gsize.x * 1000 - 8000).toFixed(2)}`);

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
const fmt = (v) => `[${v.toArray().map((x) => x.toFixed(3)).join(', ')}]`;
const a1 = axOf(pick('外框·上')), a2 = axOf(pick('纵格栅 1·上段')), a3 = axOf(pick('立柱 3000/2850'));
const a4 = axOf(withPosts.members.find((m) => m.kind === 'brace'));
ok(near(a1.x, 1) && near(a1.y, 0) && near(a1.z, 0), '外框·上 轴线 = +X', fmt(a1));
ok(near(a2.z, 1) && near(a2.x, 0), '纵格栅 轴线 = +Z', fmt(a2));
ok(near(a3.y, 1), '立柱 轴线 = +Y', fmt(a3));
// 斜撑轴线：从内端指向外端 ⇒ 平面内是 −d 方向、高度在降
ok(a4.y < -0.12 && a4.y > -0.14, '斜撑轴线仰角 ≈ −7.32°（朝外端下降）', fmt(a4));
// eulerFromBasis 自洽：还原出的局部 Y 应该等于 up 的投影
const [ex, ey, ez] = eulerFromBasis([0, 1, 0], [1, 0, 0]);
const probe2 = new THREE.Object3D();
probe2.rotation.set(THREE.MathUtils.degToRad(ex), THREE.MathUtils.degToRad(ey), THREE.MathUtils.degToRad(ez));
probe2.updateMatrix();
const ly = new THREE.Vector3(0, 1, 0).applyMatrix4(new THREE.Matrix4().makeRotationFromEuler(probe2.rotation));
ok(near(ly.x, 1, 1e-9), 'eulerFromBasis 立杆：局部 Y → 世界 +X', fmt(ly));

/* ---- 无切角构件：走的还是改动前那条 ExtrudeGeometry 分支 ------------- */
console.log('\n无切角构件（cut / cutBot 都为 null）回归');
const plain = withPosts.members.find((m) => !m.cut && !m.cutBot && m.kind === 'frame');
ok(!!plain, '找得到一根无切角构件', plain ? plain.name : '—');
if (plain) {
  const shape = plain.profile.shapes[0];
  const [b0, b1, b2, b3] = plain.profile.bbox;
  const cx = (b0 + b2) / 2, cy = (b1 + b3) / 2;
  const rs = new THREE.Shape(shape.outer.map(([x, y]) => new THREE.Vector2(x - cx, y - cy)));
  for (const h of shape.holes ?? []) {
    rs.holes.push(new THREE.Path(h.map(([x, y]) => new THREE.Vector2(x - cx, y - cy))));
  }
  const ref = new THREE.ExtrudeGeometry(rs, { depth: plain.length, bevelEnabled: false, steps: 1, curveSegments: 1 });
  ref.translate(0, 0, -plain.length / 2);
  const app = extrudeShape(shape, plain.profile, plain.length, null, null);
  const tri = (g) => (g.index ? g.index.count : g.attributes.position.count) / 3;
  ok(tri(app) === tri(ref), `${plain.name} 无切角：三角形数与裸 ExtrudeGeometry 相同`, `app ${tri(app)} / ref ${tri(ref)}`);
  app.computeBoundingBox(); ref.computeBoundingBox();
  const da = app.boundingBox.getSize(new THREE.Vector3()), dr = ref.boundingBox.getSize(new THREE.Vector3());
  ok(near(da.x, dr.x, 1e-9) && near(da.y, dr.y, 1e-9) && near(da.z, dr.z, 1e-9),
    `${plain.name} 无切角：包围盒与裸 ExtrudeGeometry 相同`, `${fmt(da)} vs ${fmt(dr)}`);
  ok(near(da.z, plain.length, 1e-9), `${plain.name} 无切角：长度没被改`, `${da.z.toFixed(3)}`);
}

/* ---- 摘要 + 导出给光栅化用 ----------------------------------------- */
const sum = describePlatforms(SPEC);
console.log('\n摘要');
console.log(`  断面 ${sum.section}`);
console.log(`  外层平台 ${sum.outer[0]} × ${sum.outer[1]}，中央平台 ${sum.ringOuter[0]} × ${sum.ringOuter[1]}，净空 ${sum.ringOpening.join(' × ')}`);
console.log(`  中央平台下边沿 ${sum.ringBottom} / 上边沿 ${sum.ringTop}（台面高差 ${sum.stepHeight}）`);
console.log(`  构件 ${sum.members} 根，下料总长 ${(sum.totalLength / 1000).toFixed(2)} m`);

const out = process.argv[2] ?? '../platform3d/platform_boxes.json';
writeFileSync(out, JSON.stringify({ spec: SPEC, derived: d, boxes, summary: sum }, null, 1), 'utf8');
console.log(`\n世界包围盒已写出：${out}`);

console.log(failed ? `\n✗ ${failed} 项断言失败` : '\n✓ 全部断言通过');
process.exit(failed ? 1 : 0);
