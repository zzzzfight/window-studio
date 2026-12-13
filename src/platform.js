/**
 * 双层平台 —— 图1 / 图2 的实际尺寸，纯数据模块（不建网格，可直接在 node 里断言）。
 *
 * 产品：一张 8000 × 6800 的外层网架平台，中央（图1 红框那块）再叠一个
 * 2400 × 1200、净空 2200 × 1000 的平台，比外层平台高 700mm。
 *
 * 全部构件都是同一根 50 × 100 × 2 方管，只是摆放方向不同：
 *   · 外周（立放）：截面 50 在平面内、100 高度方向 —— 顶面与外层平台齐平
 *   · 格栅 / 斜撑 / 中央平台（平放）：截面 100 在平面内、50 高度方向
 *   · 立柱（轴线竖直）：截面 50 × 100 落在平面上
 *
 * 坐标系与 app 一致：X/Z 是平面，Y 向上，单位 mm。
 * px/py/pz 是"截面中心 / 轴线"的位置 —— app（geometry.js）会把截面 bbox
 * 的中心对到构件原点，所以 py 要按"顶面高度减半个截面高"给。
 *
 * 45° 拼角：app 的 extrudeShape 只支持"一端斜切"（cut = {angle, dir}，切的是
 * +Z 端面），本模型先按方头下料（每根杆件的端面就落在轴线端点，角部会自然
 * 拼成一个 50×50 的实心方角），需要真拼角时给构件加 cut 字段即可。
 */

import * as THREE from 'three';

/* ------------------------------------------------------------------ */
/* 参数                                                                */
/* ------------------------------------------------------------------ */

export const SPEC = {
  W: 8000,        // 外层平台外包宽（图1 的 8000）
  D: 6800,        // 外层平台外包深（像素实测 6800，与 8000 同一比例尺）
  step: 1000,     // 格栅道距（图1 标注的 1000）
  perW: 50,       // 外周方管：平面宽度
  perH: 100,      // 外周方管：高度
  memW: 100,      // 格栅 / 斜撑 / 中央平台：平面宽度
  memH: 50,       // 格栅 / 斜撑 / 中央平台：高度
  wall: 2,        // 壁厚
  ringW: 2400,    // 中央平台外包宽（图1 的 2400）
  ringD: 1200,    // 中央平台外包深（图1 的 1200）
  raise: 702,     // 上下两块平台的台面高差（侧视图标注 702）
  posts: false,   // 旧做法：平台四角 4 根大立柱。现在改用一圈「平台支撑」，默认不画
};

/* ------------------------------------------------------------------ */
/* 截面：50 × 100 × 2 空心方管                                          */
/* ------------------------------------------------------------------ */

/**
 * 一支方管的截面 —— 就是 app 里 `profile` 的那套契约（asset.js#assetToProfile）。
 * 外环逆时针（正面积）、内孔顺时针（负面积），bbox 中心在原点，
 * 拉伸沿局部 +Z，长度区间 [-L/2, +L/2]（geometry.js 的文件头约定）。
 */
export function rectTubeProfile(w = 50, h = 100, wall = 2) {
  const x0 = -w / 2, x1 = w / 2, y0 = -h / 2, y1 = h / 2;
  const outer = [[x0, y0], [x1, y0], [x1, y1], [x0, y1]];                          // CCW
  const hole = [[x0 + wall, y0 + wall], [x0 + wall, y1 - wall],
                [x1 - wall, y1 - wall], [x1 - wall, y0 + wall]];                    // CW
  const signedArea = (pts) => {
    let s = 0;
    for (let i = 0; i < pts.length; i++) {
      const p = pts[i], q = pts[(i + 1) % pts.length];
      s += p[0] * q[1] - q[0] * p[1];
    }
    return s / 2;
  };
  const bboxOf = (pts) => [
    Math.min(...pts.map((p) => p[0])), Math.min(...pts.map((p) => p[1])),
    Math.max(...pts.map((p) => p[0])), Math.max(...pts.map((p) => p[1])),
  ];
  const label = `方管 ${w}×${h}×${wall}`;

  return {
    shapes: [{ outer, holes: [hole] }],
    styles: [{ classCode: null, layer: '0', label, face: null, section: null, material: '' }],
    loops: [
      { points: outer, hole: false, index: 0, parent: null, area: Math.abs(signedArea(outer)), bbox: bboxOf(outer) },
      { points: hole, hole: true, index: 1, parent: 0, area: Math.abs(signedArea(hole)), bbox: bboxOf(hole) },
    ],
    bbox: [x0, y0, x1, y1],
    units: 4,
    unitScale: 1,
    exactNetArea: signedArea(outer) + signedArea(hole),   // 584 mm² = 50*100 − 46*96
    asset: { name: label, defaultLength: 1500 },
    stats: { entities: 1, types: { TUBE: 1 }, expanded: 0, skipped: 0, loops: 2, shapes: 1, stitched: 0 },
  };
}

/* ------------------------------------------------------------------ */
/* 摆放：轴线方向 + 截面朝向  →  Euler XYZ（度）                          */
/* ------------------------------------------------------------------ */

/**
 * app 用 Object3D 的 Euler('XYZ') 摆放构件（geometry.js#syncMemberTransform）。
 * 已知轴线（= 构件局部 +Z）和截面 100 那一维该朝向的世界方向，求欧拉角。
 *
 * 局部 X = 5 0那一维，局部 Y = 100 那一维，局部 Z = 轴线，取右手系。
 * 用 three 自己的 setFromRotationMatrix 反解，连带处理 gimbal lock
 * （横杆轴线正好沿世界 X 就是退化情形，必须走同一套分支）。
 */
export function eulerFromBasis(axis, up) {
  const z = new THREE.Vector3(axis[0], axis[1], axis[2]).normalize();
  const h = new THREE.Vector3(up[0], up[1], up[2]).normalize();
  const y = h.clone().addScaledVector(z, -h.dot(z));    // up 投影到垂直轴线的平面
  if (y.lengthSq() < 1e-12) throw new Error('eulerFromBasis: 截面朝向与轴线平行，给不出姿态');
  y.normalize();
  const x = new THREE.Vector3().crossVectors(y, z).normalize();   // 右手系：x = y × z
  const e = new THREE.Euler().setFromRotationMatrix(new THREE.Matrix4().makeBasis(x, y, z), 'XYZ');
  return [THREE.MathUtils.radToDeg(e.x), THREE.MathUtils.radToDeg(e.y), THREE.MathUtils.radToDeg(e.z)];
}

/* ------------------------------------------------------------------ */
/* 构件表                                                              */
/* ------------------------------------------------------------------ */

/**
 * @param {object} profile  rectTubeProfile() 的返回值（几何描述，所有构件共用）
 * @param {object} spec     可覆盖 SPEC
 * @returns {{spec, derived, members}} members: [{name, kind, length, px, py, pz, rx, ry, rz}]
 */
export function platformMembers(profile, spec = SPEC) {
  const { W, D, step, perW, perH, memW, memH, ringW, ringD, raise } = spec;
  const EDGE = perW / 2;                       // 25   外周轴线到外沿
  const IN = perW;                             // 50   外周内表面 —— 格栅从这里起
  const RX0 = (W - ringW) / 2;                 // 2800 中央平台外沿（左右）
  const RX1 = RX0 + ringW;                     // 5200
  const RY0 = (D - ringD) / 2;                 // 2800 中央平台外沿（上下）
  const RY1 = RY0 + ringD;                     // 4000
  const K = W - D;                             // 1200 右下 45° 线的截距（z = x − K）
  const DH = (memW / 2) / Math.SQRT2;          // 35.355 45° 杆件端头沿轴线内缩

  const list = [];
  const push = (name, kind, ax, az, bx, bz, length, py, upWorld) => {
    const u = [(bx - ax) / length, 0, (bz - az) / length];
    const [rx, ry, rz] = eulerFromBasis(u, upWorld);
    list.push({ name, kind, length, px: (ax + bx) / 2, py, pz: (az + bz) / 2, rx, ry, rz });
  };

  /** 平放：轴线水平，截面 100 在平面内（水平的法线）、50 在高度方向 */
  const flat = (name, kind, ax, az, bx, bz, topY) => {
    const len = Math.hypot(bx - ax, bz - az);
    const ux = (bx - ax) / len, uz = (bz - az) / len;
    push(name, kind, ax, az, bx, bz, len, topY - memH / 2, [-uz, 0, ux]);
  };

  /** 立放：轴线水平，截面 50 在平面内、100 在高度方向 */
  const stand = (name, kind, ax, az, bx, bz, topY) => {
    const len = Math.hypot(bx - ax, bz - az);
    push(name, kind, ax, az, bx, bz, len, topY - perH / 2, [0, 1, 0]);
  };

  /** 立柱：轴线竖直，截面 50 × 100 落在平面上（100 沿世界 X） */
  const post = (name, x, z, y0, y1) => {
    // 轴线是 +Y，和平面内的 ax→bx 推导无关（那是零向量），所以单算。
    const len = y1 - y0;
    const [rx, ry, rz] = eulerFromBasis([0, 1, 0], [1, 0, 0]);
    list.push({ name, kind: 'post', length: len, px: x, py: (y0 + y1) / 2, pz: z, rx, ry, rz });
  };

  /* ---- 外层平台：45° 斜线决定格栅的端头 ------------------------------ */
  // 四条 45° 线：左上 z = x、右上 z = W − x、左下 z = D − x、右下 z = x − K
  const topEnd = (x) => (x <= RX0 ? x : x >= RX1 ? W - x : RY0);        // 竖杆上段收在哪
  const botEnd = (x) => (x <= RX0 ? D - x : x >= RX1 ? x - K : RY1);    // 竖杆下段收到哪
  const leftEnd = (z) => (z <= RY0 ? z : z >= RY1 ? D - z : RX0);       // 横杆左段收到哪
  const rightEnd = (z) => (z <= RY0 ? W - z : z >= RY1 ? z + K : RX1);  // 横杆右段收到哪

  /* 外周 4 根（顶面 y = 0）—— 四角直通到外包角，转角靠两块实心角块焊死，
     不再像原来那样每边各让 25 留下 50 × 50 的缺口（那就是"搭接"的观感来源）。 */
  stand('外框·上', 'frame', 0, EDGE, W, EDGE, 0);
  stand('外框·下', 'frame', 0, D - EDGE, W, D - EDGE, 0);
  stand('外框·左', 'frame', EDGE, 0, EDGE, D, 0);
  stand('外框·右', 'frame', W - EDGE, 0, W - EDGE, D, 0);

  /* 纵向格栅：每道竖杆两段，中央那一跨让给中央平台 */
  for (let i = 1; i * step < W; i++) {
    const x = i * step;
    flat(`纵格栅 ${i}·上段`, 'grid', x, IN, x, topEnd(x), 0);
    flat(`纵格栅 ${i}·下段`, 'grid', x, botEnd(x), x, D - IN, 0);
  }

  /* 竖向格栅在某高度上是"有杆子"的：上段占 z ∈ [IN, topEnd]，下段占 [botEnd, D−IN] */
  const hasVertical = (x, z) => (z >= IN && z <= topEnd(x)) || (z >= botEnd(x) && z <= D - IN);

  /**
   * 一根横杠按「焊接」规矩断开：凡是有竖杆穿过的高度，横杠就在竖杆两侧各让
   * memW/2 = 50，一根连续的横杠被切成若干段，端面直接顶在竖杆侧面上。
   * 这样每一段都能单独下料、单独焊，不会出现两根管子占同一块空间。
   */
  const splitRow = (label, kind, z, xa, xb, topY) => {
    const cuts = [];
    for (let i = 1; i * step < W; i++) {
      const x = i * step;
      // 端点正好落在竖杆上（横杠收在竖杆中心线）也算穿杆，必须让开半个截面
      if (x >= xa - 1e-6 && x <= xb + 1e-6 && hasVertical(x, z)) cuts.push(x);
    }
    cuts.sort((a, b) => a - b);
    const pieces = [];
    let cur = xa, cut = false;
    for (const x of cuts) {
      const lo = x - memW / 2, hi = x + memW / 2;
      if (hi <= cur || lo >= xb) continue;
      cut = true;
      if (lo - cur > 1) pieces.push([cur, lo]);
      cur = Math.max(cur, hi);
    }
    if (xb - cur > 1) pieces.push([cur, xb]);
    if (!cut) {
      flat(label, kind, xa, z, xb, z, topY);            // 一根到底，名字不加后缀
      return;
    }
    pieces.forEach(([a, b], k) => {
      const tag = k === 0 ? '左段' : k === pieces.length - 1 ? '右段' : `第${k}段`;
      flat(`${label}·${tag}`, kind, a, z, b, z, topY);
    });
  };

  /* 横向格栅：6 道（中央两道贴着中央平台外沿，收在平台左右两边） */
  const zs = [step, 2 * step, RY0 + memW, RY1 - memW, D - 2 * step, D - step];
  for (const z of zs) {
    splitRow(`横格栅 ${z}`, 'grid', z, IN, leftEnd(z), 0);
    splitRow(`横格栅 ${z}`, 'grid', z, rightEnd(z), W - IN, 0);
  }

  /* 四条 45° 斜撑：平面里走 45°，立面里从平台底面(652)斜下来落到外层格栅上(-25)。
     侧视图里那根长斜线就是它 —— 斜撑是唯一真正把两块平台拉在一起的杆件。 */
  const A = IN + DH;
  const padY = -memH / 2;                                  // 外层格栅轴线高度 −25
  const ringTopY = raise;                                  // 702
  const ringBotY = ringTopY - memH;                        // 652
  const brace3 = (name, xa, za, xb, zb) => {
    const dx = xb - xa, dz = zb - za, dy = ringBotY - padY;
    const len = Math.hypot(dx, dy, dz);
    const [rx, ry, rz] = eulerFromBasis([dx / len, dy / len, dz / len], [0, 1, 0]);
    list.push({ name, kind: 'brace', length: len,
      px: (xa + xb) / 2, py: (padY + ringBotY) / 2, pz: (za + zb) / 2, rx, ry, rz });
  };
  brace3('斜撑·左上', A, A, RX0 + DH, RY0 + DH);
  brace3('斜撑·右上', W - A, A, RX1 - DH, RY0 + DH);
  brace3('斜撑·左下', A, D - A, RX0 + DH, RY1 - DH);
  brace3('斜撑·右下', W - A, D - A, RX1 - DH, RY1 - DH);

  /* 中央平台：4 根，整体抬高 raise（外包 ringW × ringD，净空 = 内表面） */
  const ringTop = raise;                        // 顶面 y = 700
  const RL = RX0 + memW / 2, RR = RX1 - memW / 2;   // 2850 / 5150
  const RT = RY0 + memW / 2, RB = RY1 - memW / 2;   // 2850 / 3950
  flat('中央平台·上沿', 'ring', RL, RT, RR, RT, ringTop);
  flat('中央平台·下沿', 'ring', RL, RB, RR, RB, ringTop);
  flat('中央平台·左沿', 'ring', RL, RT, RL, RB, ringTop);
  flat('中央平台·右沿', 'ring', RR, RT, RR, RB, ringTop);

  /* 中央平台架在格栅上：凡是格栅 / 斜撑顶到平台边的地方，都补一根短竖管
     （y 从格栅底面 −50 顶到平台底面 650），一圈焊死 —— 平台不是浮在半空的，
     外圈每一根管子都真的和这块 700 高的平台接上了。 */
  const ringBottom = ringTop - memH;                 // 650
  const stubY0 = -memH;                              // −50，格栅底面
  const stubs = [];
  for (let i = 1; i * step < W; i++) {
    const x = i * step;
    if (x <= RX0 || x >= RX1) continue;              // 只有跨在平台宽度里的竖杆才顶到平台
    if (topEnd(x) === RY0) stubs.push([x, RY0]);     // 上段端头顶平台外沿
    if (botEnd(x) === RY1) stubs.push([x, RY1]);     // 下段端头顶平台外沿
  }
  for (const z of zs) {
    if (z <= RY0 + 1e-6 || z >= RY1 - 1e-6) continue;
    if (Math.abs(leftEnd(z) - RX0) < 1e-6) stubs.push([RX0, z]);
    if (Math.abs(rightEnd(z) - RX1) < 1e-6) stubs.push([RX1, z]);
  }
  // 平台四个外角已由四条斜撑顶住，不再补竖管

  const seen = new Set();
  for (const [x, z] of stubs) {
    const key = `${x.toFixed(2)}/${z.toFixed(2)}`;
    if (seen.has(key)) continue;
    seen.add(key);
    post(`平台支撑 ${x.toFixed(0)}/${z.toFixed(0)}`, x, z, stubY0, ringBottom);
  }

  /* 中央平台四角立柱（更早的做法，默认不画；要就 SPEC.posts = true） */
  if (spec.posts === true) {
    for (const x of [3 * step, W - 3 * step]) {
      for (const z of [RT, RB]) post(`立柱 ${x}/${z}`, x, z, 0, ringBottom);
    }
  }

  const derived = {
    IN, EDGE, RX0, RX1, RY0, RY1, DH,
    outer: [W, D],                                        // 外层平台外包 8000 × 6800
    stepHeight: ringTop,                                  // 中央平台顶面 700
    ringOuter: [ringW, ringD],                            // 中央平台外包 2400 × 1200
    ringOpening: [(RX1 - memW) - (RX0 + memW), (RY1 - memW) - (RY0 + memW)],   // 净空 2200 × 1000
    baseSpan: [W, D],                                     // 平面外包
    heightRange: [-perH, ringTop],                        // 最低（外周底）到最高（中央平台顶）
    count: list.length,
  };

  return { spec, derived, members: list };
}

/** 给 UI / 报告用的一句话摘要。 */
export function describePlatforms(profile, spec = SPEC) {
  const { derived, members } = platformMembers(profile, spec);
  return {
    ...derived,
    members: members.length,
    kinds: members.reduce((n, m) => { n[m.kind] = (n[m.kind] ?? 0) + 1; return n; }, {}),
    section: `${profile.bbox[2] - profile.bbox[0]} × ${profile.bbox[3] - profile.bbox[1]} × ${spec.wall}`,
    netArea: profile.exactNetArea,
    totalLength: members.reduce((n, m) => n + m.length, 0),
  };
}
