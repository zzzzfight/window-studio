/**
 * 双层平台的「实体互插」检查（无头，不需要浏览器）。
 *
 *   node scripts/test-platform-joints.mjs
 *
 * 代理说明（2026-12-13 起）：每根杆件用**切角后的凸包代理**——
 *   顶点取自 app 自己的 `extrudeShape(…, cut, cutBot)` 真实网格（含端面斜切），
 *   候选分离轴 = 局部三轴 + 两个切面法向 + 三者两两叉积（对「斜切棱柱」是完备的 SAT 轴集）。
 *   早先的版本用「断面 bbox × 长度的 OBB」当代理，完全不含端面切角，
 *   于是中央平台 45° 拼角的两根 OBB 必然在角块里互压 100mm（假报）。
 *   现在 AABB 先粗筛，再逐轴投影判交叠。
 *
 *   · 交叠 ≤ WELD（55mm）：角块 / 端面顶在别人身上，属于焊缝贴合，合格；
 *   · 斜撑 × 外框 ≤ BRACE_WELD（220mm）：斜撑外端按用户要求伸进外框里，设计允许；
 *   · 其余 > 阈值：中段互插（搭接），FAIL。
 */
import * as THREE from 'three';
import { extrudeShape, syncMemberTransform } from '../src/geometry.js';
import { platformMembers } from '../src/platform.js';

const { members } = platformMembers();

// 反例自检：塞一根「故意插进别人中段」的杆件，用来证明这个脚本确实还能抓中段互插。
// 取环料（100×150，截面最厚），缩到 300 长后整个塞进「中央平台·左沿」的中段 ——
// 这样三个方向上都有 ≥100 的实心交叠，必然越过 55mm 的焊缝阈值。
if (process.argv.includes('--counterexample')) {
  const src = members.find((m) => m.kind === 'ring');
  members.push({ ...src, name: '★反例·300 长环料整个塞进左沿中段', length: 300 });
  console.log('（反例模式：额外塞了 1 根故意中段互插的杆件，期望 FAIL）\n');
}

const TOL = 0.6;                                     // mm，小于这个的交叠当贴合毛刺
const WELD = 55;                                     // mm，角块 / 端头顶住的最大交叠
const BRACE_WELD = 220;                              // mm，斜撑外端按用户要求伸进外框里（设计允许的穿插）

/** 一根杆件的切角凸包代理：世界顶点（mm）+ 候选分离轴 + AABB */
function partOf(m) {
  const obj = new THREE.Object3D();
  syncMemberTransform(obj, m);
  obj.updateMatrixWorld(true);
  const m4 = obj.matrixWorld;

  const base = [0, 1, 2].map((i) => new THREE.Vector3().setFromMatrixColumn(m4, i).normalize());

  const geo = extrudeShape(m.profile.shapes[0], m.profile, m.length, m.cut ?? null, m.cutBot ?? null);
  const pos = geo.attributes.position;
  const seen = new Set();
  const verts = [];
  for (let i = 0; i < pos.count; i++) {
    const v = new THREE.Vector3().fromBufferAttribute(pos, i).applyMatrix4(m4).multiplyScalar(1000);
    const key = `${v.x.toFixed(3)},${v.y.toFixed(3)},${v.z.toFixed(3)}`;
    if (seen.has(key)) continue;
    seen.add(key);
    verts.push(v);
  }

  // 端面切角的法向（截面局部坐标 → 世界），两根端面各一个
  for (const [c, end] of [[m.cut, 1], [m.cutBot, -1]]) {
    if (!c) continue;
    const t = Math.tan(THREE.MathUtils.degToRad(Math.min(80, Math.abs(Number(c.angle) || 0))));
    const dir = THREE.MathUtils.degToRad(Number(c.dir) || 0);
    const nx = (end > 0 ? t : -t) * Math.cos(dir);
    const ny = (end > 0 ? t : -t) * Math.sin(dir);
    const n = new THREE.Vector3(nx, ny, 1).normalize();
    base.push(new THREE.Vector3()
      .addScaledVector(base[0], n.x).addScaledVector(base[1], n.y).addScaledVector(base[2], n.z)
      .normalize());
  }

  // 轴集 = 上面这些基向量 + 两两叉积（去重）
  const axes = [];
  const addAxis = (v) => {
    if (v.lengthSq() < 1e-12) return;
    const u = v.clone().normalize();
    if (axes.some((a) => Math.abs(a.dot(u)) > 0.999)) return;
    axes.push(u);
  };
  for (const b of base) addAxis(b);
  for (let i = 0; i < base.length; i++) {
    for (let j = i + 1; j < base.length; j++) addAxis(new THREE.Vector3().crossVectors(base[i], base[j]));
  }

  const box = new THREE.Box3();
  for (const v of verts) box.expandByPoint(v);
  return { m, verts, axes, box };
}

/** 逐轴投影 SAT：返回交叠深度（任一轴分开 > TOL 即视为不相交） */
function penetration(a, b) {
  if (!a.box.intersectsBox(b.box)) return 0;
  let best = Infinity;
  for (const axis of [...a.axes, ...b.axes]) {
    let amin = Infinity, amax = -Infinity, bmin = Infinity, bmax = -Infinity;
    for (const v of a.verts) { const d = v.dot(axis); if (d < amin) amin = d; if (d > amax) amax = d; }
    for (const v of b.verts) { const d = v.dot(axis); if (d < bmin) bmin = d; if (d > bmax) bmax = d; }
    const ov = Math.min(amax, bmax) - Math.max(amin, bmin);
    if (ov < -TOL) return 0;                        // 这条轴上已经分开
    best = Math.min(best, ov);
  }
  return best === Infinity ? 0 : Math.max(0, best);
}

const parts = members.map(partOf);
const hits = [];
for (let i = 0; i < parts.length; i++) {
  for (let j = i + 1; j < parts.length; j++) {
    const p = penetration(parts[i], parts[j]);
    if (p > TOL) hits.push({ a: members[i], b: members[j], depth: p });
  }
}

const isBracePair = (h) => (h.a.kind === 'brace' && h.b.kind === 'frame') || (h.b.kind === 'brace' && h.a.kind === 'frame');
const weld = hits.filter((h) => h.depth <= (isBracePair(h) ? BRACE_WELD : WELD));
const crossing = hits.filter((h) => h.depth > (isBracePair(h) ? BRACE_WELD : WELD));

console.log(`构件 ${members.length} 根，两两 ${parts.length * (parts.length - 1) / 2} 对（切角凸包代理）`);
console.log(`  焊缝贴合（≤${WELD}mm，角块 / 端面顶住）${weld.filter((h) => !isBracePair(h)).length} 对`);
console.log(`  斜撑 × 外框（≤${BRACE_WELD}mm，斜撑按用户要求伸进外框里）${weld.filter(isBracePair).length} 对`);

if (!crossing.length) {
  console.log(`OK 没有中段互插的杆件（${members.length} 根全部是端面顶住 / 分开 / 角块叠焊）`);
  process.exit(0);
}
console.log(`FAIL ${crossing.length} 对杆件中段互插（>${WELD}mm，属于搭接）：`);
for (const h of crossing.sort((x, y) => y.depth - x.depth).slice(0, 40)) {
  console.log(`  ${h.depth.toFixed(1).padStart(6)} mm  ${h.a.name}  ×  ${h.b.name}`);
}
if (crossing.length > 40) console.log(`  … 还有 ${crossing.length - 40} 对`);
process.exit(1);
