/**
 * Offline checks for the `.wsasset.json` consumer.
 *
 * The point of this file is that every area formula here is the *same closed-form
 * formula* the CAD plugin uses (Core/Contour.cs). So the real asset produced by
 * `WS_ASSET` is treated as the authority: if our port drifts, the areas stop
 * matching the numbers the file itself carries and this test says so.
 *
 *   node scripts/test-asset.mjs
 */
import fs from 'node:fs';
import * as THREE from 'three';
import {
  parseAsset,
  assetToProfile,
  checkAsset,
  describeAsset,
  orphanCavities,
  loopArea,
  loopPoints,
  loopPerimeter,
  segmentArea,
  appendArcPoints,
  ASSET_SCHEMA,
} from '../src/asset.js';
import {
  extrudeShape,
  splitFacesByNormal,
  makeConforming,
  sectionCenter,
  toThreeShape,
} from '../src/geometry.js';
import { extractProfile } from '../src/dxf.js';

let pass = 0;
let fail = 0;
const failures = [];

function ok(cond, label) {
  if (cond) {
    pass++;
  } else {
    fail++;
    failures.push(label);
    console.log(`FAIL ${label}`);
  }
}

function near(actual, expected, tol, label) {
  const d = Math.abs(actual - expected);
  const good = d <= tol;
  if (!good) {
    fail++;
    failures.push(label);
    console.log(`FAIL ${label}\n     actual   ${actual}\n     expected ${expected}\n     delta    ${d}`);
  } else {
    pass++;
  }
}

function eq(actual, expected, label) {
  ok(actual === expected, `${label} (got ${JSON.stringify(actual)}, want ${JSON.stringify(expected)})`);
}

/** Build a one-part, one-loop asset by hand. */
function synthetic(loops, extra = {}) {
  const outer = loops.find((l) => !l.hole);
  return {
    schema: ASSET_SCHEMA,
    code: 'SYN',
    series: '',
    name: 'SYN',
    defaultLength: 100,
    spanU: 0,
    spanV: 0,
    classes: [{ code: 'M-ALU', name: '铝', material: '铝', faceColor: '#B8BEC6', sectionColor: '#8C949E' }],
    parts: [
      {
        classCode: 'M-ALU',
        layer: '实心-铝',
        handle: '',
        area: null,
        perimeter: null,
        contour: {
          segmentCount: outer.xy.length / 2,
          outerArea: null,
          holeArea: null,
          netArea: null,
          isValid: true,
          loops,
        },
      },
    ],
    ...extra,
  };
}

const rectLoop = (x, y, w, h, hole = false, parent = -1) => ({
  closed: true,
  hole,
  depth: hole ? 1 : 0,
  parent,
  area: null,
  perimeter: null,
  xy: [x, y, x + w, y, x + w, y + h, x, y + h],
  bulges: [0, 0, 0, 0],
});

/* ================================================================== */
console.log('--- 1. arc math (vs Core/Contour.cs) ---');
/* ================================================================== */

eq(segmentArea(10, 0), 0, '1a zero bulge contributes no area');

{
  const r = 7;
  near(segmentArea(2 * r, 1), (Math.PI * r * r) / 2, 1e-9, '1b semicircle segment area = pi r^2 / 2');
}

{
  // Two semicircle bulges on the same diameter = one full disc, traversed CCW.
  const r = 7;
  const loop = { xy: [0, 0, 2 * r, 0], bulges: [1, 1] };
  near(loopArea(loop), Math.PI * r * r, 1e-9, '1c full circle from two bulges = pi r^2');
}

{
  // 90 degrees: tan(22.5 deg). Segment area = r^2 (pi/4 - 1/2).
  const r = 5;
  const b = Math.tan(Math.PI / 8);
  near(b, 0.414213562373095, 1e-15, '1d tan(22.5deg)');
  near(segmentArea(r * Math.SQRT2, b), r * r * (Math.PI / 4 - 0.5), 1e-9, '1d quarter-arc segment area');
}

{
  // Discretisation must land on the arc, not cut the corner.
  const r = 10;
  const out = [0, 0];
  appendArcPoints(out, 0, 0, 2 * r, 0, 1, 6);
  const pts = [];
  for (let i = 0; i + 1 < out.length; i += 2) pts.push([out[i], out[i + 1]]);
  const last = pts[pts.length - 1];
  near(last[0], 2 * r, 1e-12, '1e arc discretisation ends exactly on the endpoint (x)');
  near(last[1], 0, 1e-12, '1e arc discretisation ends exactly on the endpoint (y)');
  // Every sampled point must sit on the circle centred at (r, 0).
  let worst = 0;
  for (const [x, y] of pts) worst = Math.max(worst, Math.abs(Math.hypot(x - r, y) - r));
  ok(worst < 1e-9, `1e all samples lie on the circle (worst ${worst})`);
  // A positive bulge from (0,0) to (2r,0) sweeps CCW, i.e. under the chord.
  ok(pts.some(([, y]) => y < -r * 0.9), '1e positive bulge bows CCW (below the chord here)');
}

{
  // Perimeter of a full circle from two bulges.
  const r = 3;
  const loop = { xy: [0, 0, 2 * r, 0], bulges: [1, 1] };
  near(loopPerimeter(loop), 2 * Math.PI * r, 1e-9, '1f circle perimeter = 2 pi r');
}

/* ================================================================== */
console.log('--- 2. rect with a rect hole ---');
/* ================================================================== */

{
  const asset = synthetic([rectLoop(0, 0, 100, 50), rectLoop(10, 10, 40, 20, true, 0)]);
  const { asset: parsed, problems } = parseAsset(JSON.stringify(asset));
  eq(problems.length, 0, '2a hand-built asset parses with no problems');

  const outer = parsed.parts[0].loops[0];
  const hole = parsed.parts[0].loops[1];
  near(Math.abs(loopArea(outer)), 5000, 1e-9, '2b outer rect area');
  near(Math.abs(loopArea(hole)), 800, 1e-9, '2c hole rect area');

  const profile = assetToProfile(parsed);
  eq(profile.shapes.length, 1, '2d one shape');
  eq(profile.shapes[0].holes.length, 1, '2e one hole bound to it');
  eq(profile.stats.loops, 2, '2f two loops counted');
  near(profile.bbox[2] - profile.bbox[0], 100, 1e-9, '2g bbox width');
  near(profile.bbox[3] - profile.bbox[1], 50, 1e-9, '2h bbox height');
}

/* ================================================================== */
console.log('--- 3. rounded rectangle (arcs on every corner) ---');
/* ================================================================== */

{
  const W = 100;
  const H = 60;
  const r = 10;
  const t = Math.tan(Math.PI / 8);
  const xy = [r, 0, W - r, 0, W, r, W, H - r, W - r, H, r, H, 0, H - r, 0, r];
  const bulges = [0, t, 0, t, 0, t, 0, t];
  const loop = { xy, bulges };

  const expected = W * H - (4 - Math.PI) * r * r;
  near(loopArea(loop), expected, 1e-9, '3a rounded rect area = W*H - (4-pi) r^2');

  // Sanity: dropping the arc terms must under-report, not match.
  const chords = { xy, bulges: [0, 0, 0, 0, 0, 0, 0, 0] };
  ok(loopArea(chords) < expected, '3b ignoring bulges under-reports the area');

  // And the discretised point count must exceed the control-point count.
  const pts = loopPoints(loop, 6);
  ok(pts.length > xy.length / 2, `3c arcs add points (${xy.length / 2} -> ${pts.length})`);
}

/* ================================================================== */
console.log('--- 4. the real asset produced by WS_ASSET ---');
/* ================================================================== */

const REAL = 'samples/85___TMP.wsasset.json';
let realAsset = null;
let realProfile = null;

{
  const exists = fs.existsSync(REAL);
  ok(exists, `4a sample exists (${REAL})`);
  if (exists) {
    const { asset, problems, warnings } = parseAsset(fs.readFileSync(REAL, 'utf8'));
    eq(problems.length, 0, '4b parses with no problems');
    eq(warnings.length, 0, `4c no warnings${warnings.length ? `: ${warnings[0]}` : ''}`);
    realAsset = asset;

    eq(asset.schema, ASSET_SCHEMA, '4d schema');
    eq(asset.code, '85___TMP', '4e code');
    eq(asset.defaultLength, 150, '4f defaultLength');
    eq(asset.parts.length, 1, '4g one part');
    eq(asset.parts[0].loops.length, 3, '4h three loops');
    eq(asset.parts[0].loops.filter((l) => l.hole).length, 2, '4i two of them are voids');
    eq(asset.parts[0].classCode, 'M-ALU', '4j classified as aluminium');

    const d = describeAsset(asset);
    eq(d.parts, 1, '4k describe: parts');
    eq(d.holes, 2, '4l describe: holes');

    // The heart of the test: recompute every loop with our own formula.
    // 8 rows = 3 loop areas + outerArea + holeArea + netArea + the two cross-field
    // rows (projectedArea, and the soft contourArea one) added in section 9's spirit.
    const chk = checkAsset(asset);
    const bad = chk.rows.filter((r) => !r.ok && !r.soft);
    eq(chk.rows.length, 8, '4m eight area rows checked');
    ok(chk.ok, `4n every area matches the file (${bad.length} bad${bad.length ? `: ${bad[0].what} file=${bad[0].file} mine=${bad[0].mine}` : ''})`);
    ok(
      chk.rows.every((r) => r.ok || r.soft),
      '4n2 no hard failures (a soft row is allowed to disagree)'
    );
    ok(
      chk.rows.find((r) => r.soft)?.ok === true,
      '4n3 single-part asset: contourArea agrees, so its soft row is fine'
    );

    // Spot-check the documented numbers.
    near(Math.abs(loopArea(asset.parts[0].loops[0])), 970.21247608068279, 1e-6, '4o outer loop area');
    near(Math.abs(loopArea(asset.parts[0].loops[1])), 171.22750240630279, 1e-6, '4p first void area');
    near(Math.abs(loopArea(asset.parts[0].loops[2])), 480.91741910904358, 1e-6, '4q second void area');
    near(asset.parts[0].contour.netArea, 318.06755456434644, 1e-9, '4r net area');
    near(
      Math.abs(loopArea(asset.parts[0].loops[0])) -
        Math.abs(loopArea(asset.parts[0].loops[1])) -
        Math.abs(loopArea(asset.parts[0].loops[2])),
      asset.parts[0].contour.netArea,
      1e-6,
      '4s outer - voids = net'
    );

    realProfile = assetToProfile(asset);
    eq(realProfile.shapes.length, 1, '4t one solid shape');
    eq(realProfile.shapes[0].holes.length, 2, '4u two holes subtracted');
    // spanU/spanV are the CONTROL-POINT (ring vertex) box, so read the raw `xy`
    // array -- `points` is already the arc-expanded ring, which pokes a hair
    // past the chord box (measured 0.0011mm of 46.4mm on the 85 threshold).
    let cx0 = Infinity, cy0 = Infinity, cx1 = -Infinity, cy1 = -Infinity;
    for (const L of asset.parts[0].loops) {
      for (let i = 0; i + 1 < (L.xy?.length ?? 0); i += 2) {
        const x = L.xy[i];
        const y = L.xy[i + 1];
        if (x < cx0) cx0 = x;
        if (y < cy0) cy0 = y;
        if (x > cx1) cx1 = x;
        if (y > cy1) cy1 = y;
      }
    }
    near(cx1 - cx0, asset.spanU, 1e-9, '4v control-point box width = spanU');
    near(cy1 - cy0, asset.spanV, 1e-9, '4w control-point box height = spanV');
    near(realProfile.bbox[2] - realProfile.bbox[0], asset.spanU, 0.002, '4v2 discretised box width ~ spanU');
    near(realProfile.bbox[3] - realProfile.bbox[1], asset.spanV, 0.002, '4w2 discretised box height ~ spanV');
    near(realProfile.exactNetArea, asset.parts[0].contour.netArea, 1e-12, '4x exactNetArea carried through');
    eq(realProfile.styles[0].face, '#B8BEC6', '4y face colour inherited from the class');
    eq(realProfile.styles[0].section, '#8C949E', '4z section colour inherited from the class');
  }
}

/* ================================================================== */
console.log('--- 5. splitFacesByNormal ---');
/* ================================================================== */

if (realProfile) {
  const L = realAsset.defaultLength;
  const geo = extrudeShape(realProfile.shapes[0], realProfile, L);
  const total = Math.floor(geo.attributes.position.count / 3);
  const parts = splitFacesByNormal(geo);

  ok(parts.capTris > 0, `5a cap faces found (${parts.capTris})`);
  ok(parts.wallTris > 0, `5b wall faces found (${parts.wallTris})`);
  eq(parts.capTris + parts.wallTris + parts.degenerate, total, '5c every triangle is cap, wall or degenerate');

  // Area check: the wall area must be perimeter * length, the cap area net*2.
  const area3 = (g) => {
    const pos = g.attributes.position;
    let a = 0;
    const p = new THREE.Vector3();
    const q = new THREE.Vector3();
    const r = new THREE.Vector3();
    const c1 = new THREE.Vector3();
    const c2 = new THREE.Vector3();
    for (let i = 0; i < pos.count; i += 3) {
      p.fromBufferAttribute(pos, i);
      q.fromBufferAttribute(pos, i + 1);
      r.fromBufferAttribute(pos, i + 2);
      a += c1.subVectors(q, p).cross(c2.subVectors(r, p)).length() / 2;
    }
    return a;
  };
  const wallArea = area3(parts.walls);
  // The wall follows the DISCRETISED ring, so the exact arc perimeter is always
  // a hair longer (measured 2.1mm^2 out of 54702, i.e. 0.004%). Compare against
  // the expanded ring, and keep the exact-perimeter bound as an upper limit.
  const ringLen = realAsset.parts[0].loops.reduce((s, L) => {
    const pts = loopPoints(L);
    let n = 0;
    for (let i = 0; i < pts.length; i++) {
      const p = pts[i];
      const q = pts[(i + 1) % pts.length];
      n += Math.hypot(q[0] - p[0], q[1] - p[1]);
    }
    return s + n;
  }, 0);
  const exactPerim = realAsset.parts[0].loops.reduce((s, L) => s + loopPerimeter(L), 0);
  near(wallArea, ringLen * L, ringLen * L * 1e-4, '5d wall area = discretised ring length x length');
  ok(ringLen <= exactPerim + 1e-9, `5d2 discretised ring (${ringLen.toFixed(4)}) <= exact perimeter (${exactPerim.toFixed(4)})`);

  const capArea = area3(parts.caps);
  near(capArea, realProfile.exactNetArea * 2, realProfile.exactNetArea * 2 * 2e-3, '5e cap area = net area x 2');
}

/* ================================================================== */
console.log('--- 6. end to end: extrusion is watertight with the right volume ---');
/* ================================================================== */

if (realProfile) {
  const L = realAsset.defaultLength;
  const group = new THREE.Group();
  for (const s of realProfile.shapes) group.add(new THREE.Mesh(extrudeShape(s, realProfile, L)));

  const edgeCount = new Map();
  let volume = 0;
  let tris = 0;
  const key = (v) => v.map((n) => n.toFixed(5)).join(',');
  group.traverse((o) => {
    if (!o.isMesh) return;
    const pos = o.geometry.attributes.position;
    for (let i = 0; i < pos.count; i += 3) {
      tris++;
      const v = [0, 1, 2].map((k) => [pos.getX(i + k), pos.getY(i + k), pos.getZ(i + k)]);
      for (let k = 0; k < 3; k++) {
        const e = [key(v[k]), key(v[(k + 1) % 3])].sort().join('|');
        edgeCount.set(e, (edgeCount.get(e) || 0) + 1);
      }
      const [a, b, c] = v;
      volume +=
        (a[0] * (b[1] * c[2] - b[2] * c[1]) -
          a[1] * (b[0] * c[2] - b[2] * c[0]) +
          a[2] * (b[0] * c[1] - b[1] * c[0])) /
        6;
    }
  });

  let open = 0;
  let nonManifold = 0;
  for (const c of edgeCount.values()) {
    if (c === 1) open++;
    else if (c > 2) nonManifold++;
  }

  eq(open, 0, '6a no open edges');
  eq(nonManifold, 0, '6b no non-manifold edges');

  const expected = realProfile.exactNetArea * L;
  // The end cap is the DISCRETISED polygon, so its area is a touch smaller than
  // the exact arc area and the volume lands just under (measured 1.8mm^3 of
  // 47710, i.e. 0.004%). Discretisation can only shrink it, never inflate it.
  near(volume, expected, expected * 5e-4, '6c volume = net area x length');
  ok(volume <= expected + 1e-6, `6c2 discretised volume ${volume.toFixed(1)} <= exact ${expected.toFixed(1)}`);
  console.log(
    `     ${tris} triangles, volume ${Math.round(volume)} mm3, expected ${Math.round(expected)} mm3`
  );
}

/* ================================================================== */
console.log('--- 7. rejects bad input ---');
/* ================================================================== */

{
  eq(parseAsset('{').problems.length, 1, '7a broken JSON is rejected');
  eq(parseAsset('[]').problems.length, 2, '7b top-level array is rejected (schema + no parts)');
  eq(parseAsset('{"schema":"ws.asset/2","parts":[]}').problems.length, 2, '7c wrong schema + no parts');
  const { problems } = parseAsset(JSON.stringify({ schema: ASSET_SCHEMA, parts: [{}] }));
  eq(problems.length, 1, '7d a part with no loops is a problem');
}

/* ================================================================== */
console.log('--- 8. makeConforming must not break a profile that needs no repair ---');
/* ================================================================== */

// This pins the sliver test in geometry.js makeConforming. The 85 threshold asset
// arrives already manifold (0 open / 0 non-manifold) but has 12 near-collinear
// arc points whose sliver triangles earcut already emitted; a naive "vertex lies
// on this edge" test cut all 12 and turned the mesh into 12 open / 24
// non-manifold. The DXF demo is the other half of the story: it really is broken
// (12 open edges) and must still be repaired. Both directions are checked here.
{
  const raw = (tris) => {
    const counts = new Map();
    const key = (v) => v.map((n) => n.toFixed(5)).join(',');
    for (const t of tris) {
      for (let k = 0; k < 3; k++) {
        const e = [key(t[k]), key(t[(k + 1) % 3])].sort().join('|');
        counts.set(e, (counts.get(e) || 0) + 1);
      }
    }
    let open = 0;
    let nonManifold = 0;
    for (const c of counts.values()) {
      if (c === 1) open++;
      else if (c > 2) nonManifold++;
    }
    return { open, nonManifold };
  };

  const readTris = (geo) => {
    const pos = geo.attributes.position;
    const out = [];
    for (let i = 0; i < pos.count; i += 3) {
      out.push([0, 1, 2].map((k) => [pos.getX(i + k), pos.getY(i + k), pos.getZ(i + k)]));
    }
    return out;
  };

  // --- 8a: the asset profile is already clean, so conforming must be a no-op.
  const geo = extrudeShape(realProfile.shapes[0], realProfile, realAsset.defaultLength);
  const before = readTris(geo);
  const statsBefore = raw(before);
  const after = readTris(makeConforming(geo));
  const statsAfter = raw(after);
  eq(statsBefore.open, 0, '8a asset mesh starts watertight');
  eq(statsBefore.nonManifold, 0, '8b asset mesh starts manifold');
  eq(after.length, before.length, '8c asset mesh is left untouched (no wasted cuts)');
  eq(statsAfter.open, 0, '8d asset mesh still has no open edges');
  eq(statsAfter.nonManifold, 0, '8e asset mesh still has no non-manifold edges');

  // --- 8b: the DXF demo genuinely has T-junctions and must still be repaired.
  // Build the raw extrusion by hand: extrudeShape() conforms internally, so it
  // cannot show us the broken starting mesh.
  const demo = extractProfile(fs.readFileSync('samples/demo-85.dxf', 'utf8'));
  const demoRaw = new THREE.ExtrudeGeometry(toThreeShape(demo.shapes[0], sectionCenter(demo)), {
    depth: 1500,
    bevelEnabled: false,
    steps: 1,
    curveSegments: 1,
  });
  demoRaw.translate(0, 0, -750);
  const demoBefore = raw(readTris(demoRaw));
  ok(demoBefore.open > 0, `8f demo DXF starts broken (${demoBefore.open} open edges)`);
  const demoConformed = makeConforming(demoRaw);
  const demoAfter = raw(readTris(demoConformed));
  eq(demoAfter.open, 0, '8g demo DXF is repaired to watertight');
  eq(demoAfter.nonManifold, 0, '8h demo DXF ends manifold');
  console.log(
    `     demo: ${demoBefore.open} open -> ${demoAfter.open}, ` +
      `${Math.floor(demoRaw.attributes.position.count / 3)} -> ` +
      `${Math.floor(demoConformed.attributes.position.count / 3)} triangles`
  );
}

/* ================================================================== */
/* 9. 整樘断面：9 块材料 + 9 个空腔，其中 2 个空腔没有宿主              */
/* ------------------------------------------------------------------ */
/* 85门下槛tmp.wsasset.json 是用户实机跑出来的真文件——一次选中了整个门槛断面
 * 的 18 个面域。其中 2 个「空腔」面域落在全部 9 个材料环之外（形心点在多边形
 * 内穷举过），所以插件不减它们是对的：那里本来就没有材料可挖。但这暴露了两件
 * 事，这节把它们钉死：
 *   ① 插件把这两个无宿主的空腔做成了一个「只有孔、没有外环」的 part，它的
 *      netArea 是负数。谁要是把 part 的净面积无脑求和，就会少算一块料
 *      （1213.353 而不是 1244.407）。消费端必须认 projectedArea。
 *   ② contourArea 是「把全部空腔一律减掉」的朴素值，和 projectedArea 不是一
 *      回事：必须看得见，但不能当成文件被改坏。 */
{
  const text = fs.readFileSync('samples/85门下槛tmp.wsasset.json', 'utf8');
  const { asset, problems, warnings } = parseAsset(text);
  eq(problems.length, 0, '9a whole-section asset parses clean');
  eq(warnings.length, 2, '9b two orphan cavities reported');
  eq(asset.code, '85门下槛tmp', '9c code keeps its Chinese');
  eq(asset.defaultLength, 150, '9d default length');
  eq(asset.parts.length, 2, '9e two parts (the 2nd is the orphan-shell part)');

  const outersOf = (p) => p.loops.filter((L) => !L.hole).length;
  const holesOf = (p) => p.loops.filter((L) => L.hole).length;
  eq(outersOf(asset.parts[0]), 9, '9f nine material loops');
  eq(holesOf(asset.parts[0]), 7, '9g seven properly hosted cavities');
  eq(outersOf(asset.parts[1]), 0, '9h the orphan part has no outer loop');
  eq(holesOf(asset.parts[1]), 2, '9i it carries exactly the two orphans');

  near(asset.projectedArea, 1244.4072587848525, 1e-9, '9j projectedArea is the authority');
  near(asset.contourArea, 1213.3532946973655, 1e-9, '9k contourArea is the naive figure');
  ok(asset.projectedArea > asset.contourArea, '9l the naive figure under-counts material');

  const profile = assetToProfile(asset);
  eq(profile.shapes.length, 9, '9m nine solids');
  eq(profile.loops.length, 18, '9n all 18 loops carried');
  eq(profile.styles.length, 9, '9o nine styles');
  near(profile.exactNetArea, asset.projectedArea, 1e-9, '9p exactNetArea follows projectedArea');
  ok(Math.abs(profile.exactNetArea - asset.contourArea) > 30, '9q ...and is not the naive sum');
  eq(Math.max(...profile.shapes.map((s) => s.holes.length)), 2, '9r a shape with two holes');

  const orphans = orphanCavities(asset);
  eq(orphans.length, 2, '9s orphanCavities finds both');
  near(orphans.reduce((n, o) => n + o.area, 0), 31.053964087487067, 1e-9, '9t orphan area total');

  const check = checkAsset(asset);
  ok(check.ok, '9u cross-field check passes (soft rows excluded)');
  const soft = check.rows.filter((r) => r.soft);
  eq(soft.length, 1, '9v one soft row');
  ok(!soft[0].ok, '9w ...and it does record the contourArea disagreement');

  const d = describeAsset(asset);
  eq(d.orphanHoles, 2, '9x describeAsset reports the orphans');
  eq(d.classes.length, 1, '9y one class (M-ALU)');
  console.log(
    `     whole section: ${profile.shapes.length} solids / 18 loops / ` +
      `net ${profile.exactNetArea} mm² (naive ${asset.contourArea})`
  );
}

/* ================================================================== */
console.log('');
console.log(`${pass} pass, ${fail} fail`);
if (fail) {
  console.log('failed:', failures.join(' | '));
  process.exitCode = 1;
}
