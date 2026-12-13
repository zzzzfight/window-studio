/**
 * 双层平台 —— 按图1（平面）、侧视图、节点大样（100 × 150 中央平台 + 702）的实际尺寸。
 * 纯数据模块，不建网格：可直接在 node 里断言，也可以让前端一次生成全部构件。
 *
 * 产品：外层 8000 × 6800 网架平台；中央（图1 红框那块）再叠一块
 *       外包 2400 × 1200、净空 2200 × 1000 的平台。
 *
 * 断面与摆放（用户 2026-12-13 口述 + 节点大样）：
 *   · 中央平台：100（平面）× 150（高度）
 *   · 其余全是 50 × 100 方管，只是摆放方向不同：
 *       - 外周 4 根：立放（50 在平面内、100 在高度方向），顶面与外层平台顶面齐平 y = 0
 *       - 格栅：平放（100 在平面内、50 在高度方向）—— 图1 画的就是 100 平面宽
 *       - 斜撑：50 横宽 × 100（斜立面内）—— 节点大样里标的那个 100
 *
 * 节点（节点大样）：
 *   · 斜撑下边沿从「外框内角」起步（y = 0），抬到「中央平台下外角」（y = ringBottom），
 *     与中央平台的下边沿**对齐**（用户要求）。
 *   · 外端伸进外框里，在「过外框外角的竖直平分面」上切一刀 —— 就是"把相交部分做个截面切角"。
 *     （严丝合缝的角部切口要沿两根外框面各切一刀，app 的 cut 只支持单端单面，这里用平分面近似。）
 *
 * 坐标系与 app 一致：X/Z 是平面，Y 向上，单位 mm。
 * px/py/pz 是"截面中心 / 轴线"的位置 —— geometry.js 会把截面 bbox 的中心对到构件原点。
 */

import * as THREE from 'three';

/* ------------------------------------------------------------------ */
/* 参数                                                                */
/* ------------------------------------------------------------------ */

export const SPEC = {
  W: 8000,          // 外层平台外包宽（图1 的 8000）
  D: 6800,          // 外层平台外包深（与 8000 同一比例尺实测）
  step: 1000,       // 格栅道距（图1 标注的 1000）
  perW: 50,         // 外周方管：平面宽度
  perH: 100,        // 外周方管：高度
  gridW: 100,       // 格栅：平面宽度（图1 画的就是 100）
  gridH: 50,        // 格栅：高度
  braceW: 50,       // 斜撑：横宽（平面内）
  braceH: 100,      // 斜撑：斜立面内的高度（节点大样的 100）
  ringSecW: 100,    // 中央平台方管：平面宽度（用户口述）
  ringSecH: 150,    // 中央平台方管：高度（用户口述）
  wall: 2,          // 壁厚（用户口述）
  ringOuterW: 2400, // 中央平台外包宽（图1 的 2400）
  ringOuterD: 1200, // 中央平台外包深（图1 的 1200）
  ringBottom: 500,  // 中央平台**下边沿**到外层平台顶面（y=0）的高度：用户 2026-12-13 定「上下平台底面差 600」且下层底面 −100
  stubs: true,      // 平台四周一圈短支撑（把中央平台焊在格栅上）
  posts: false,     // 旧做法：四角大立柱
};

/* ------------------------------------------------------------------ */
/* 截面                                                                */
/* ------------------------------------------------------------------ */

/**
 * 一支方管的截面 —— 就是 app 里 `profile` 的那套契约（asset.js#assetToProfile）。
 * 外环逆时针（正面积）、内孔顺时针（负面积），bbox 中心在原点，
 * 拉伸沿局部 +Z，长度区间 [-L/2, +L/2]（geometry.js 的文件头约定）。
 * 局部 X = 平面内那一维（摆放时由 up 决定朝向），局部 Y = 另一维。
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
    exactNetArea: signedArea(outer) + signedArea(hole),   // 50×100×2 → 584 mm²
    asset: { name: label, defaultLength: 1500 },
    stats: { entities: 1, types: { TUBE: 1 }, expanded: 0, skipped: 0, loops: 2, shapes: 1, stitched: 0 },
  };
}

/* ------------------------------------------------------------------ */
/* 摆放：轴线方向 + 截面朝向 → Euler XYZ（度）                          */
/* ------------------------------------------------------------------ */

/**
 * app 用 Object3D 的 Euler('XYZ') 摆放构件（geometry.js#syncMemberTransform）。
 * 已知轴线（= 构件局部 +Z）和截面某一维该朝向的世界方向，求欧拉角：
 * 局部 Y = up 在垂直轴线平面内的投影，局部 X = Y × Z（右手系）。
 * 用 three 自己的 setFromRotationMatrix 反解，连带处理 gimbal lock。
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
 * @param {object} spec 可覆盖 SPEC
 * @returns {{spec, profiles, derived, members}}
 *   profiles: {base, ring} 两种截面（50×100×2 / 100×150×2）
 *   members: [{profile, name, kind, length, px, py, pz, rx, ry, rz, cut}]
 *            cut = {angle, dir} 只作用在 +Z 那一端（geometry.js#extrudeShape）
 */
export function platformMembers(spec = SPEC) {
  const {
    W, D, step, perW, perH, gridW, gridH,
    braceW, braceH, ringSecW, ringSecH, wall,
    ringOuterW, ringOuterD, ringBottom,
  } = spec;

  const profiles = {
    base: rectTubeProfile(perW, perH, wall),        // 50 × 100 × 2
    ring: rectTubeProfile(ringSecW, ringSecH, wall), // 100 × 150 × 2
  };

  const EDGE = perW / 2;                          // 25     外周轴线到外沿
  const IN = perW;                                // 50     外周内表面
  const RX0 = (W - ringOuterW) / 2;               // 2800   中央平台外沿（左）
  const RX1 = RX0 + ringOuterW;                    // 5200
  const RY0 = (D - ringOuterD) / 2;               // 2800   中央平台外沿（上）
  const RY1 = RY0 + ringOuterD;                    // 4000
  const K = W - D;                                // 1200   右下 45° 线的截距（z = x − K）
  const DH = (braceW / 2) * Math.SQRT2;            // 35.355 斜撑平面投影边线到轴线的偏移
  const RING_TOP = ringBottom + ringSecH;          // 852    中央平台顶面
  const A = braceH / 2;                            // 50     斜撑截面半高（斜立面内）

  const list = [];
  const push = (profile, name, kind, ax, az, bx, bz, length, py, upWorld, cut = null, cutBot = null) => {
    const u = [(bx - ax) / length, 0, (bz - az) / length];
    const [rx, ry, rz] = eulerFromBasis(u, upWorld);
    list.push({ profile, name, kind, length, px: (ax + bx) / 2, py, pz: (az + bz) / 2, rx, ry, rz, cut, cutBot });
  };

  /** 平放（100 在平面内、50 在高度方向）：轴线水平 */
  const flat = (name, kind, ax, az, bx, bz, topY) => {
    const len = Math.hypot(bx - ax, bz - az);
    const ux = (bx - ax) / len, uz = (bz - az) / len;
    push(profiles.base, name, kind, ax, az, bx, bz, len, topY - gridH / 2, [-uz, 0, ux]);
  };

  /** 立放（50 在平面内、100 在高度方向）：轴线水平 */
  const stand = (name, kind, ax, az, bx, bz, topY) => {
    const len = Math.hypot(bx - ax, bz - az);
    push(profiles.base, name, kind, ax, az, bx, bz, len, topY - perH / 2, [0, 1, 0]);
  };

  /**
   * 中央平台：立放 100 × 150，**两端 45° 拼角（组角）焊接**，下边沿落在 ringBottom。
   *   下料长 = **外包那一维的尺寸**（2400 / 1200），不是轴线长（2300 / 1100）：
   *   45° 拼角的两根，端面拼缝是同一条对角线（外角 → 内角），
   *   所以毛料两端都必须留到外沿 ⇒ 下料长 = 轴线长 + 截面宽（= 外包尺寸）。
   *   拼角切法：端面整面倾斜 45°，从「外沿那条棱」起坡，到「内沿」正好让出 100 = 截面宽；
   *   这样两根的对角线重合，四个角严丝合缝（轴线长做法会缺掉 50×50 的外角）。
   *   ox/oz 是本构件「由里向外」的方向 ⇒ 决定斜面往哪边倒。
   *   cut 的 {dir, pivot}：u_s（斜度加深方向）从外沿指向内沿 ⇒
   *   dir = 0（外沿在局部 X 负侧）/ 180（正侧）；pivot = −ringSecW/2（u_s 坐标上「外沿棱」的位置）。
   */
  const ring = (name, ax, az, bx, bz, ox, oz) => {
    const axis = Math.hypot(bx - ax, bz - az);
    const len = axis + ringSecW;                       // 外包尺寸（两端各多半个截面宽）
    const ux = (bx - ax) / axis, uz = (bz - az) / axis;
    const xA = [uz, 0, -ux];                     // 局部 X 的世界方向（up=[0,1,0] ⇒ xA = up × axis）
    const outward = (ox * xA[0] + oz * xA[2]) < 0 ? -1 : 1;
    const mitre = { angle: 45, dir: outward < 0 ? 0 : 180, pivot: -ringSecW / 2 };
    push(profiles.ring, name, 'ring', ax, az, bx, bz, len, ringBottom + ringSecH / 2, [0, 1, 0],
      mitre, { ...mitre });
  };

  /** 竖直短支撑（截面落在平面上的 50 × 100 杆） */
  const post = (name, x, z, y0, y1) => {
    const [rx, ry, rz] = eulerFromBasis([0, 1, 0], [1, 0, 0]);
    list.push({ profile: profiles.base, name, kind: 'post', length: y1 - y0,
      px: x, py: (y0 + y1) / 2, pz: z, rx, ry, rz, cut: null });
  };

  /**
   * 斜撑（节点大样那条斜线）。
   *   sx/sz 外框内角 —— 下边沿起点，高度 y = 0
   *   cx/cz 中央平台外角 —— 下边沿终点，高度 y = ringBottom
   * 轴线 = 下边沿平面沿截面法向抬 A(=50)；外端在「过外框外角的竖直平分面」上切一刀。
   */
  const brace = (name, sx, sz, cx, cz) => {
    const run = Math.hypot(cx - sx, cz - sz);              // 平面内投影长度 2750√2
    const alpha = Math.atan2(ringBottom, run);             // 下边沿仰角 ≈ 10.23°
    const tanA = Math.tan(alpha), sinA = Math.sin(alpha), cosA = Math.cos(alpha);
    const d = [(cx - sx) / run, 0, (cz - sz) / run];       // 平面方向：外框内角 → 平台外角
    const upP = [-sinA * d[0], cosA, -sinA * d[2]];        // 斜立面内的"上"（⊥轴线，在竖直面内）
    // 轴线点：σ 是从外框内角沿 d 量的平面坐标；下边沿高 tanA·σ，轴线再抬 A
    const at = (sigma) => ([
      sx + sigma * d[0],
      tanA * (sigma + A * sinA) + A * cosA,
      sz + sigma * d[2],
    ]);
    const P_IN = at(run - A * sinA);           // 下边沿正好落在平台外角点上（两下边沿对齐）
    const P_OUT = at(-IN * Math.SQRT2);        // 轴线交「过外框外角的竖直平分面」（外角在内角的 √2·IN 处）

    const U = new THREE.Vector3(P_OUT[0] - P_IN[0], P_OUT[1] - P_IN[1], P_OUT[2] - P_IN[2]);
    const length = U.length();
    U.normalize();
    const yA = new THREE.Vector3(0, 1, 0).addScaledVector(U, -U.y).normalize();  // 局部 Y = 斜立面内的"上"
    const xA = new THREE.Vector3().crossVectors(yA, U).normalize();              // 局部 X = 横宽那一维
    // 切面法向 = 平面方向 d（取与轴线同向的一支）→ 换算成 cut 的 {angle, dir}
    const n = new THREE.Vector3(d[0], 0, d[2]);
    if (n.dot(U) < 0) n.negate();
    const nx = n.dot(xA), ny = n.dot(yA), nz = n.dot(U);
    const cut = {
      angle: THREE.MathUtils.radToDeg(Math.atan2(Math.hypot(nx, ny), nz)),
      dir: THREE.MathUtils.radToDeg(Math.atan2(ny, nx)),
    };
    const [rx, ry, rz] = eulerFromBasis([U.x, U.y, U.z], [0, 1, 0]);
    list.push({ profile: profiles.base, name, kind: 'brace', length, cut,
      px: (P_IN[0] + P_OUT[0]) / 2, py: (P_IN[1] + P_OUT[1]) / 2, pz: (P_IN[2] + P_OUT[2]) / 2,
      rx, ry, rz });
  };

  /* ---- 四条 45° 线：格栅的端头收在斜撑平面投影的边线上 ------------------ */
  const topEnd = (x) => (x <= RX0 ? x - DH : x >= RX1 ? W - x - DH : RY0);   // 竖杆上段
  const botEnd = (x) => (x <= RX0 ? D - x + DH : x >= RX1 ? x - K + DH : RY1); // 竖杆下段
  const leftEnd = (z) => (z <= RY0 ? z + DH : z >= RY1 ? D - z + DH : RX0);   // 横杆左段
  const rightEnd = (z) => (z <= RY0 ? W - z - DH : z >= RY1 ? z + K - DH : RX1); // 横杆右段

  /* 外周 4 根（顶面 y = 0）：直通到外包角，四角靠实心角块焊死 */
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

  /** 竖向格栅在某高度上是"有杆子"的：上段占 z ∈ [IN, topEnd]，下段占 [botEnd, D−IN] */
  const hasVertical = (x, z) => (z >= IN && z <= topEnd(x)) || (z >= botEnd(x) && z <= D - IN);

  /**
   * 一根横杠按焊接规矩断开：凡是有竖杆穿过的高度，横杠就在竖杆两侧各让 gridW/2 = 50，
   * 一根连续的横杠被切成若干段，端面直接顶在竖杆侧面上 —— 每段能单独下料、单独焊。
   */
  const splitRow = (label, kind, z, xa, xb, topY) => {
    const cuts = [];
    for (let i = 1; i * step < W; i++) {
      const x = i * step;
      if (x >= xa - 1e-6 && x <= xb + 1e-6 && hasVertical(x, z)) cuts.push(x);
    }
    cuts.sort((a, b) => a - b);
    const pieces = [];
    let cur = xa, cut = false;
    for (const x of cuts) {
      const lo = x - gridW / 2, hi = x + gridW / 2;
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
  const zs = [step, 2 * step, RY0 + ringSecW, RY1 - ringSecW, D - 2 * step, D - step];
  for (const z of zs) {
    splitRow(`横格栅 ${z}`, 'grid', z, IN, leftEnd(z), 0);
    splitRow(`横格栅 ${z}`, 'grid', z, rightEnd(z), W - IN, 0);
  }

  /* 四条 45° 斜撑：从外框四角斜上到中央平台四角（节点大样那条斜线） */
  brace('斜撑·左上', IN, IN, RX0, RY0);
  brace('斜撑·右上', W - IN, IN, RX1, RY0);
  brace('斜撑·左下', IN, D - IN, RX0, RY1);
  brace('斜撑·右下', W - IN, D - IN, RX1, RY1);

  /* 中央平台 4 根：外包 2400 × 1200、净空 2200 × 1000，下边沿 = ringBottom */
  const RL = RX0 + ringSecW / 2, RR = RX1 - ringSecW / 2;   // 2850 / 5150
  const RT = RY0 + ringSecW / 2, RB = RY1 - ringSecW / 2;   // 2850 / 3950
  ring('中央平台·上沿', RL, RT, RR, RT, 0, -1);    // 外沿朝 −z
  ring('中央平台·下沿', RL, RB, RR, RB, 0, 1);     // 外沿朝 +z
  ring('中央平台·左沿', RL, RT, RL, RB, -1, 0);    // 外沿朝 −x
  ring('中央平台·右沿', RR, RT, RR, RB, 1, 0);     // 外沿朝 +x

  /* 平台一圈短支撑：凡是格栅端头顶到平台外沿的地方，都补一根竖管
     （y 从格栅底面 −50 顶到平台下边沿），把平台焊在外层网架上。 */
  const stubs = [];
  if (spec.stubs !== false) {
    for (let i = 1; i * step < W; i++) {
      const x = i * step;
      if (x <= RX0 || x >= RX1) continue;
      if (topEnd(x) === RY0) stubs.push([x, RY0]);
      if (botEnd(x) === RY1) stubs.push([x, RY1]);
    }
    for (const z of zs) {
      if (z <= RY0 + 1e-6 || z >= RY1 - 1e-6) continue;
      if (Math.abs(leftEnd(z) - RX0) < 1e-6) stubs.push([RX0, z]);
      if (Math.abs(rightEnd(z) - RX1) < 1e-6) stubs.push([RX1, z]);
    }
  }
  const seen = new Set();
  for (const [x, z] of stubs) {
    const key = `${x.toFixed(2)}/${z.toFixed(2)}`;
    if (seen.has(key)) continue;
    seen.add(key);
    post(`平台支撑 ${x.toFixed(0)}/${z.toFixed(0)}`, x, z, -gridH, ringBottom);
  }

  /* 中央平台四角立柱（更早的做法，默认不画；要就 SPEC.posts = true） */
  if (spec.posts === true) {
    for (const x of [3 * step, W - 3 * step]) {
      for (const z of [RT, RB]) post(`立柱 ${x}/${z}`, x, z, 0, ringBottom);
    }
  }

  const derived = {
    IN, EDGE, RX0, RX1, RY0, RY1, DH,
    outer: [W, D],                                             // 外层平台外包
    ringOuter: [ringOuterW, ringOuterD],                       // 中央平台外包
    ringOpening: [(RX1 - ringSecW) - (RX0 + ringSecW),         // 中央平台净空 2200 × 1000
                  (RY1 - ringSecW) - (RY0 + ringSecW)],
    ringSection: [ringSecW, ringSecH],                         // 100 × 150
    braceSection: [braceW, braceH],                           // 50（横宽）× 100（斜立面内）
    ringBottom,                                                // 702  下边沿高度
    ringTop: RING_TOP,                                         // 852  上边沿高度
    stepHeight: RING_TOP,                                      // 台面高差
    baseSpan: [W, D],
    heightRange: [-perH, RING_TOP],                           // −100 ~ 852
    count: list.length,
  };

  return { spec, profiles, derived, members: list };
}

/** 给 UI / 报告用的一句话摘要。 */
export function describePlatforms(spec = SPEC) {
  const { derived, members } = platformMembers(spec);
  return {
    ...derived,
    members: members.length,
    kinds: members.reduce((n, m) => { n[m.kind] = (n[m.kind] ?? 0) + 1; return n; }, {}),
    section: `中央平台 ${SPEC.ringSecW}×${SPEC.ringSecH}×${SPEC.wall}，其余 ${SPEC.perW}×${SPEC.perH}×${SPEC.wall}`,
    totalLength: members.reduce((n, m) => n + m.length, 0),
  };
}
