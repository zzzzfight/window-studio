/**
 * `.wsasset.json` —— 数字资产文件（CAD 插件 ↔ WorkBuddy 之间唯一的契约）。
 *
 * 规范见 `cad-plugin/数字资产格式.md`，`schema` 为 `ws.asset/1`。
 * 这个模块是**只读的消费端**：把文件还原成剖面（外环 + 孔），
 * 好喂进现有的挤出流水线（`geometry.js` / `members.js`）。
 *
 * 必须照办的几条约定：
 *   - 坐标单位 mm；`xy` 是扁平数组 `[x0,y0,x1,y1,…]`，**已经归一化过**（min = 0）
 *   - `bulges[i]` 是第 i 段（点 i → 点 i+1，最后一段接回点 0）的凸度，
 *     **`bulge = tan(θ/4)`**，θ 是圆弧包含角；`0` = 直线，正 = 逆时针，
 *     半圆 = 1，90° 圆角 = tan(22.5°) ≈ 0.414213562373095
 *   - `hole` 是**参数／设计意图**，几何只是默认值 —— 一律以文件里的 `hole` 为准
 *   - 面积用「鞋带 + 扇形面积项」，与插件 `Core/Contour.cs` 同一公式，
 *     这样还原出来的数字才能和 CAD 内核的 `Region.Area` 对上
 */

export const ASSET_SCHEMA = 'ws.asset/1';

/** 圆弧离散的最大步长（度）。越小越圆，代价是点数。 */
export const MAX_STEP_DEG = 6;

/* ------------------------------------------------------------------ */
/* 圆弧 / 面积：与 Core/Contour.cs 的 ArcMath 逐行对应                  */
/* ------------------------------------------------------------------ */

/** 圆弧扇形面积（弦与弧之间那块，带符号）。`bulge = tan(θ/4)`。 */
export function segmentArea(chord, bulge) {
  if (Math.abs(bulge) < 1e-12 || chord <= 0) return 0;
  const b = bulge;
  const num = (1 + b * b) * (1 + b * b) * Math.atan(b) - b * (1 - b * b);
  return (chord * chord * num) / (8 * b * b);
}

/**
 * 把一段圆弧离散成折线，**不含起点、含终点**，直接追加进 `out`（扁平数组）。
 *
 * 圆心由弦中点沿「弦方向左法向」偏移 `h = c / (2·tan(θ/2))` 得到，
 * 从起点方位角起按 θ 的符号扫过 θ —— 正 bulge 就是逆时针弧。
 * 末点强制写成精确端点，避免累积误差在缝合／上色时对不上。
 */
export function appendArcPoints(out, x0, y0, x1, y1, bulge, maxStepDeg = MAX_STEP_DEG) {
  if (Math.abs(bulge) < 1e-12) {
    out.push(x1, y1);
    return;
  }
  const dx = x1 - x0;
  const dy = y1 - y0;
  const c = Math.hypot(dx, dy);
  if (c < 1e-12) {
    out.push(x1, y1);
    return;
  }

  const th = 4 * Math.atan(bulge);
  const nx = -dy / c;
  const ny = dx / c;
  const h = c / (2 * Math.tan(th / 2));
  const cx = (x0 + x1) / 2 + nx * h;
  const cy = (y0 + y1) / 2 + ny * h;

  const r = c / (2 * Math.abs(Math.sin(th / 2)));
  const a0 = Math.atan2(y0 - cy, x0 - cx);

  const step = Math.max(1, maxStepDeg);
  let steps = Math.ceil(((Math.abs(th) * 180) / Math.PI) / step);
  if (steps < 1) steps = 1;

  for (let i = 1; i <= steps; i++) {
    const a = a0 + (th * i) / steps;
    out.push(cx + r * Math.cos(a), cy + r * Math.sin(a));
  }
  out[out.length - 2] = x1;
  out[out.length - 1] = y1;
}

/** 一个环 → 点列 `[[x,y],…]`。闭合环返回的首尾点**不重复**。 */
export function loopPoints(loop, maxStepDeg = MAX_STEP_DEG) {
  const xy = loop?.xy ?? [];
  const bulges = loop?.bulges ?? [];
  const n = Math.floor(xy.length / 2);
  if (n === 0) return [];

  const out = [xy[0], xy[1]];
  for (let i = 0; i < n; i++) {
    const j = (i + 1) % n;
    appendArcPoints(
      out,
      xy[i * 2],
      xy[i * 2 + 1],
      xy[j * 2],
      xy[j * 2 + 1],
      bulges[i] ?? 0,
      maxStepDeg
    );
  }
  // 闭合环：最后一段的终点就是起点，去掉重复的那个点。
  if (out.length >= 4 && Math.hypot(out[0] - out[out.length - 2], out[1] - out[out.length - 1]) < 1e-9) {
    out.length -= 2;
  }

  const pts = [];
  for (let i = 0; i + 1 < out.length; i += 2) pts.push([out[i], out[i + 1]]);
  return pts;
}

/**
 * 有符号面积：顶点鞋带 + 每段圆弧的扇形面积项（正 = 逆时针）。
 * 圆弧项是关键 —— 只算离散点会系统性偏小。
 *
 * 结构上逐行照搬 `cad-plugin/src/Core/Contour.cs:242`：先把**未除二的**鞋带和
 * `2·SegmentArea` 累进同一个和，最后整体乘 `0.5`。等价于「弦多边形面积 +
 * Σ 扇形面积」，不能写成「先除二、再加 2·SegmentArea」——那会多算一倍。
 */
export function loopArea(loop) {
  const xy = loop?.xy ?? [];
  const bulges = loop?.bulges ?? [];
  const n = Math.floor(xy.length / 2);
  if (n < 2) return 0;

  let s = 0;
  for (let i = 0; i < n; i++) {
    const j = (i + 1) % n;
    const x0 = xy[i * 2];
    const y0 = xy[i * 2 + 1];
    const x1 = xy[j * 2];
    const y1 = xy[j * 2 + 1];
    s += x0 * y1 - x1 * y0;
    const chord = Math.hypot(x1 - x0, y1 - y0);
    s += 2 * segmentArea(chord, bulges[i] ?? 0);
  }
  return 0.5 * s;
}

/** 环的周长（直线段 + 圆弧弧长）。 */
export function loopPerimeter(loop) {
  const xy = loop?.xy ?? [];
  const bulges = loop?.bulges ?? [];
  const n = Math.floor(xy.length / 2);
  let p = 0;
  for (let i = 0; i < n; i++) {
    const j = (i + 1) % n;
    const chord = Math.hypot(xy[j * 2] - xy[i * 2], xy[j * 2 + 1] - xy[i * 2 + 1]);
    const b = bulges[i] ?? 0;
    if (Math.abs(b) < 1e-12 || chord <= 0) {
      p += chord;
    } else {
      const th = 4 * Math.atan(b);
      p += Math.abs((chord * th) / (2 * Math.sin(th / 2)));
    }
  }
  return p;
}

/* ------------------------------------------------------------------ */
/* 解析 + 校验                                                         */
/* ------------------------------------------------------------------ */

const num = (v) => (typeof v === 'number' && Number.isFinite(v) ? v : null);

/**
 * 解析并校验一份资产文件。
 * 返回 `{ asset, problems, warnings }` —— `problems` 是硬错误（文件不能用），
 * `warnings` 是可疑但不致命（比如面积对不上、bulge 数组长度不对）。
 */
export function parseAsset(text) {
  const problems = [];
  const warnings = [];

  let raw;
  try {
    raw = JSON.parse(text);
  } catch (err) {
    return { asset: null, problems: [`不是合法的 JSON：${err.message}`], warnings };
  }
  if (!raw || typeof raw !== 'object') {
    return { asset: null, problems: ['顶层不是一个对象'], warnings };
  }

  if (raw.schema !== ASSET_SCHEMA) {
    problems.push(`schema 是 ${JSON.stringify(raw.schema)}，本版本只认 ${ASSET_SCHEMA}`);
  }
  if (!Array.isArray(raw.parts) || raw.parts.length === 0) {
    problems.push('没有 parts[]，文件里没有任何部件');
  }

  const classes = Array.isArray(raw.classes) ? raw.classes : [];
  const classByCode = new Map(classes.map((c) => [c.code, c]));

  const parts = [];
  for (const [pi, p] of (raw.parts ?? []).entries()) {
    const contour = p?.contour ?? {};
    const loops = Array.isArray(contour.loops) ? contour.loops : [];
    if (loops.length === 0) {
      problems.push(`parts[${pi}]（${p?.classCode ?? '?'}）没有 loops[]，这个部件没有轮廓`);
    }

    const built = [];
    for (const [li, L] of loops.entries()) {
      const nPts = Math.floor((L?.xy?.length ?? 0) / 2);
      if (nPts < 3) {
        warnings.push(`parts[${pi}].loops[${li}] 只有 ${nPts} 个点，已跳过`);
        continue;
      }
      const bulges = Array.isArray(L.bulges) ? L.bulges : [];
      if (bulges.length !== 0 && bulges.length !== nPts) {
        warnings.push(
          `parts[${pi}].loops[${li}] 的 bulges 有 ${bulges.length} 个，点有 ${nPts} 个，按缺失段补 0 处理`
        );
      }
      built.push({
        index: li,
        closed: L.closed !== false,
        hole: L.hole === true,
        depth: num(L.depth) ?? 0,
        parent: num(L.parent) ?? -1,
        area: num(L.area),
        perimeter: num(L.perimeter),
        xy: L.xy,
        bulges,
        points: loopPoints({ xy: L.xy, bulges }),
      });
    }

    if (built.length === 0 && loops.length > 0) {
      problems.push(`parts[${pi}] 的 ${loops.length} 个 loop 全都不足 3 个点，没有可用轮廓`);
    }

    for (const L of built) {
      if (L.hole && (L.parent < 0 || L.parent >= built.length)) {
        warnings.push(`parts[${pi}] 里有一个 hole 的 parent=${L.parent} 指不到任何环，已当作落单的孔`);
      }
    }

    parts.push({
      classCode: p?.classCode ?? '',
      layer: p?.layer ?? '',
      handle: p?.handle ?? '',
      area: num(p?.area),
      perimeter: num(p?.perimeter),
      contour: {
        segmentCount: num(contour.segmentCount) ?? 0,
        outerArea: num(contour.outerArea),
        holeArea: num(contour.holeArea),
        netArea: num(contour.netArea),
        isValid: contour.isValid !== false,
      },
      loops: built,
      cls: classByCode.get(p?.classCode) ?? null,
    });
  }

  const asset = {
    schema: raw.schema,
    code: String(raw.code ?? ''),
    series: String(raw.series ?? ''),
    name: String(raw.name ?? ''),
    defaultLength: num(raw.defaultLength) ?? 1500,
    spanU: num(raw.spanU) ?? 0,
    spanV: num(raw.spanV) ?? 0,
    originU: num(raw.originU) ?? 0,
    originV: num(raw.originV) ?? 0,
    cutAxis: num(raw.cutAxis) ?? 1,
    projectedSegments: num(raw.projectedSegments) ?? 0,
    projectedArea: num(raw.projectedArea),
    contourArea: num(raw.contourArea),
    classes,
    parts,
    raw,
  };

  return { asset, problems, warnings };
}

/* ------------------------------------------------------------------ */
/* 资产 → 剖面（喂给现有的挤出流水线）                                  */
/* ------------------------------------------------------------------ */

/**
 * 每个「实心」环变成一个 shape，`parent` 指向它的那些 `hole` 环变成它的孔。
 *
 * 为什么不是一个部件一个 shape：同一图层上的材料可能是不相连的好几块
 * （`PartBuilder.Build` 按图层分组，所以一个 part 里可以有多个外层环）。
 *
 * **环的绕向必须归一化**（外环逆时针、孔顺时针），和 `dxf.js:401` 一样。
 * CAD 给的绕向是任意的：85 门槛这份文件三个环全是顺时针。`ExtrudeGeometry`
 * 的侧壁是照着输入的绕向生成的，而端盖的三角化（earcut）会自己把绕向摆正，
 * 于是绕向不对时端盖和侧壁的法向互相打架 —— 表面照样闭合、面积照样对，
 * 但散度定理算出来的体积会离谱（实测 178140 mm³ vs 正确 47710 mm³）。
 * 这里用 `loopArea`（带圆弧项的闭式面积）判向，比离散多边形更可靠。
 */
export function assetToProfile(asset) {
  const shapes = [];
  const styles = [];
  const loops = [];
  let skippedHoles = 0;

  for (const part of asset.parts) {
    const cls = part.cls;
    const style = {
      classCode: part.classCode,
      layer: part.layer,
      label: cls?.name ?? part.classCode ?? '',
      face: cls?.faceColor ?? null,
      section: cls?.sectionColor ?? null,
      material: cls?.material ?? '',
    };

    const outers = part.loops.filter((L) => !L.hole && L.points.length >= 3);
    const holes = part.loops.filter((L) => L.hole);
    for (const L of part.loops) loops.push(L);

    for (const outer of outers) {
      const myHoles = holes.filter((h) => h.parent === outer.index && h.points.length >= 3);
      skippedHoles += holes.filter((h) => h.parent === outer.index && h.points.length < 3).length;
      shapes.push({
        outer: oriented(outer.points, loopArea(outer) < 0, true),
        holes: myHoles.map((h) => oriented(h.points, loopArea(h) > 0, false)),
      });
      styles.push(style);
    }
  }

  const bbox = shapesBounds(shapes);

  // 精确净面积。文件里的 projectedArea 是权威值——米重和成本就是按它算的
  // （它是"最终实体的 XY 投影面积"）。
  // 退路是逐 part 求 netArea 之和，但必须跳过"一个外环都没有"的 part：那种 part
  // 是空腔找不到宿主时的产物，netArea 是负数，把它加进来会凭空少算一块料。
  // 实测 85门下槛tmp：1244.407（权威）vs 1213.353（朴素求和），差 31.054。
  const solidParts = asset.parts.filter((p) =>
    p.loops.some((L) => !L.hole && L.points.length >= 3)
  );
  const summedNet = solidParts.reduce((sum, p) => sum + (p.contour.netArea ?? 0), 0);
  const exactNetArea =
    Number.isFinite(asset.projectedArea) && asset.projectedArea > 0
      ? asset.projectedArea
      : summedNet;

  return {
    shapes,
    styles,
    loops,
    bbox,
    units: 4,
    unitScale: 1,
    exactNetArea,
    asset,
    stats: {
      entities: asset.parts.length,
      types: { ASSET: asset.parts.length },
      expanded: 0,
      skipped: skippedHoles,
      loops: loops.length,
      shapes: shapes.length,
      stitched: 0,
    },
  };
}

/** Reverse a ring when its winding is the wrong way round (see `assetToProfile`). */
function oriented(points, flip) {
  return flip ? [...points].reverse() : points;
}

function shapesBounds(shapes) {
  let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
  const eat = (pts) => {
    for (const [x, y] of pts) {
      if (x < minX) minX = x;
      if (y < minY) minY = y;
      if (x > maxX) maxX = x;
      if (y > maxY) maxY = y;
    }
  };
  for (const s of shapes) {
    eat(s.outer);
    for (const h of s.holes) eat(h);
  }
  if (!Number.isFinite(minX)) return [0, 0, 0, 0];
  return [minX, minY, maxX, maxY];
}

/* ------------------------------------------------------------------ */
/* 自检：还原出来的几何 vs 文件自己的数字                                */
/* ------------------------------------------------------------------ */

/**
 * 拿文件里声明的每个环面积、以及 part 级的外环／孔／净面积，和
 * 我们用同一套公式重算的值对一遍。这是「文件没被改坏、公式没写错」的当场证据。
 *
 * 返回 `{ rows, ok }`，`rows` 每项 `{ what, file, mine, delta, ok }`。
 */
export function checkAsset(asset, tol = 1e-6) {
  const rows = [];
  const push = (what, file, mine, soft = false) => {
    const delta = file === null || mine === null ? null : mine - file;
    rows.push({
      what,
      file,
      mine,
      delta,
      soft,
      ok: delta === null ? false : Math.abs(delta) <= Math.max(tol, Math.abs(file) * 1e-9),
    });
  };

  asset.parts.forEach((part, pi) => {
    const tag = `parts[${pi}]${part.classCode ? ` ${part.classCode}` : ''}`;

    let outer = 0;
    let hole = 0;
    part.loops.forEach((L, li) => {
      const mine = loopArea(L);
      if (L.area !== null) push(`${tag}.loops[${li}].area`, L.area, mine);
      if (L.hole) hole += Math.abs(mine);
      else outer += Math.abs(mine);
    });

    if (part.contour.outerArea !== null) push(`${tag}.outerArea`, part.contour.outerArea, outer);
    if (part.contour.holeArea !== null) push(`${tag}.holeArea`, part.contour.holeArea, hole);
    if (part.contour.netArea !== null) push(`${tag}.netArea`, part.contour.netArea, outer - hole);
  });

  // 跨字段对账。文件里三个"总面积"不是同一个东西，必须分清：
  //   projectedArea = 最终实体的 XY 投影面积（权威，米重和成本按它算）
  //   contourArea   = 把全部空腔一律减掉的朴素值
  // 求和时跳过"只带孔、不带外环"的空壳 part（见 orphanCavities）。
  const solid = asset.parts.filter((p) =>
    p.loops.some((L) => !L.hole && L.points.length >= 3)
  );
  const summed = solid.reduce((n, p) => n + (p.contour.netArea ?? 0), 0);
  if (Number.isFinite(asset.projectedArea)) {
    push('projectedArea', asset.projectedArea, summed);
  }
  if (Number.isFinite(asset.contourArea)) {
    // soft：这两个数不一致是插件已知的口径问题（空腔落在材料之外时，朴素全减
    // 会多减），不代表文件被改坏，所以不参与 ok 判定，但要看得见。
    push('contourArea（朴素全减，仅供参考）', asset.contourArea, summed, true);
  }

  return { rows, ok: rows.every((r) => r.ok || r.soft) };
}

/**
 * 找不到宿主的空腔：它们不在任何材料环里。
 *
 * 减掉它们是**空操作**（那里本来就没有材料），所以不影响净面积——但也说明这块的
 * 图层标记和面域边界对不上，值得回 CAD 看一眼。实测 85门下槛tmp 有两块：18.729 与
 * 12.325 mm²，形心分别约 (45.3, 14.9) 与 (50.8, 13.7)。
 */
export function orphanCavities(asset) {
  const out = [];
  for (const part of asset.parts) {
    if (part.loops.some((L) => !L.hole && L.points.length >= 3)) continue;
    for (const L of part.loops) {
      if (L.hole) out.push({ area: Math.abs(L.area ?? loopArea(L)), layer: part.layer });
    }
  }
  return out;
}

/** 一句话摘要，给信息面板用。 */
export function describeAsset(asset) {
  const parts = asset.parts.length;
  const loops = asset.parts.reduce((n, p) => n + p.loops.length, 0);
  const holes = asset.parts.reduce((n, p) => n + p.loops.filter((L) => L.hole).length, 0);
  const cls = new Set(asset.parts.map((p) => p.classCode).filter(Boolean));
  const orphans = orphanCavities(asset);
  return {
    parts,
    loops,
    holes,
    classes: [...cls],
    orphanHoles: orphans.length,
    orphanArea: orphans.reduce((n, o) => n + o.area, 0),
  };
}
