import DxfParser from 'dxf-parser';

const TAU = Math.PI * 2;

/* ------------------------------------------------------------------ */
/* geometry helpers                                                    */
/* ------------------------------------------------------------------ */

export function signedArea(points) {
  let a = 0;
  for (let i = 0; i < points.length; i++) {
    const p = points[i], q = points[(i + 1) % points.length];
    a += p[0] * q[1] - q[0] * p[1];
  }
  return a / 2;
}

function pointInPolygon(pt, poly) {
  let inside = false;
  const [x, y] = pt;
  for (let i = 0, j = poly.length - 1; i < poly.length; j = i++) {
    const xi = poly[i][0], yi = poly[i][1];
    const xj = poly[j][0], yj = poly[j][1];
    if ((yi > y) !== (yj > y) && x < ((xj - xi) * (y - yi)) / (yj - yi) + xi) {
      inside = !inside;
    }
  }
  return inside;
}

function cleanLoop(points, tol = 0.001) {
  const out = [];
  for (const p of points) {
    const q = out[out.length - 1];
    if (!q || Math.hypot(p[0] - q[0], p[1] - q[1]) > tol) out.push([p[0], p[1]]);
  }
  while (out.length > 1 && Math.hypot(out[0][0] - out[out.length - 1][0], out[0][1] - out[out.length - 1][1]) <= tol) {
    out.pop();
  }
  return out;
}

/** Tessellate a polyline bulge (DXF arc segment) into intermediate points. */
function bulgePoints(p1, p2, bulge, maxSagitta = 0.02) {
  if (!bulge || Math.abs(bulge) < 1e-9) return [];
  const dx = p2[0] - p1[0], dy = p2[1] - p1[1];
  const chord = Math.hypot(dx, dy);
  if (chord < 1e-9) return [];
  const theta = 4 * Math.atan(bulge);
  const R = chord / (2 * Math.sin(theta / 2));
  const mx = (p1[0] + p2[0]) / 2, my = (p1[1] + p2[1]) / 2;
  const nx = -dy / chord, ny = dx / chord;
  const h = R * Math.cos(theta / 2);
  const cx = mx + nx * h, cy = my + ny * h;
  const r = Math.abs(R);
  const a0 = Math.atan2(p1[1] - cy, p1[0] - cx);
  const step = Math.min(Math.PI / 12, Math.max(0.04, 2 * Math.acos(Math.max(-1, Math.min(1, 1 - maxSagitta / Math.max(r, 1e-6))))));
  const n = Math.max(2, Math.ceil(Math.abs(theta) / step));
  const pts = [];
  for (let i = 1; i < n; i++) {
    const a = a0 + (theta * i) / n;
    pts.push([cx + r * Math.cos(a), cy + r * Math.sin(a)]);
  }
  return pts;
}

function arcToPoints(cx, cy, r, a0, a1, maxSagitta = 0.05) {
  let sweep = a1 - a0;
  if (sweep <= 0) sweep += TAU;
  const step = Math.min(Math.PI / 12, Math.max(0.04, 2 * Math.acos(Math.max(-1, Math.min(1, 1 - maxSagitta / Math.max(r, 1e-6))))));
  const n = Math.max(4, Math.ceil(sweep / step));
  const pts = [];
  for (let i = 0; i <= n; i++) {
    const a = a0 + (sweep * i) / n;
    pts.push([cx + r * Math.cos(a), cy + r * Math.sin(a)]);
  }
  return pts;
}

/* --- spline / ellipse -------------------------------------------------
 * Needed because AutoCAD turns the curved parts of a profile into SPLINE
 * entities the moment you EXPLODE a Region, and real profile drawings are
 * full of ELLIPSE arcs (fillet runs). Until these were handled, extractProfile
 * counted them in stats.skipped and the outline came out open.
 */

/** de Boor evaluation of a B-spline at parameter u. */
function deBoor(cps, knots, degree, u) {
  let k = degree;
  while (k < cps.length - 1 && u >= knots[k + 1]) k++;
  const d = [];
  for (let j = 0; j <= degree; j++) {
    const c = cps[k - degree + j] ?? cps[cps.length - 1];
    d.push([c[0], c[1]]);
  }
  for (let r = 1; r <= degree; r++) {
    for (let j = degree; j >= r; j--) {
      const den = knots[k + 1 + j - r] - knots[k - degree + j];
      const a = den > 1e-12 ? (u - knots[k - degree + j]) / den : 0;
      d[j][0] = (1 - a) * d[j - 1][0] + a * d[j][0];
      d[j][1] = (1 - a) * d[j - 1][1] + a * d[j][1];
    }
  }
  return d[degree];
}

/** Sample a DXF SPLINE into a polyline. Falls back to a clamped uniform knot vector. */
function splineToPoints(cps, knots, degree) {
  const deg = Math.max(1, Math.min(degree ?? 3, cps.length - 1));
  let kn = knots && knots.length >= cps.length + deg + 1 ? knots : null;
  if (!kn) {
    kn = [];
    const span = cps.length - deg;
    for (let i = 0; i < cps.length + deg + 1; i++) {
      if (i <= deg) kn.push(0);
      else if (i >= cps.length) kn.push(1);
      else kn.push(span > 0 ? (i - deg) / span : 0);
    }
  }
  const u0 = kn[deg], u1 = kn[cps.length];
  const n = Math.max(16, Math.min(256, cps.length * 8));
  const pts = [];
  for (let i = 0; i <= n; i++) {
    const u = i === n ? u1 - 1e-9 : u0 + (u1 - u0) * (i / n);
    pts.push(deBoor(cps, kn, deg, Math.min(Math.max(u, u0), u1 - 1e-9)));
  }
  return pts;
}

/** Sample a DXF ELLIPSE (major-axis vector + ratio + radians) into a polyline. */
function ellipseToPoints(e, m) {
  const c = applyMat(m, e.center);
  const M = e.majorAxisEndPoint ?? { x: 1, y: 0 };
  const ux = m.a * M.x + m.c * M.y;
  const uy = m.b * M.x + m.d * M.y;
  const ratio = e.axisRatio && e.axisRatio > 0 ? e.axisRatio : 1;
  const vx = -uy * ratio, vy = ux * ratio;
  const t0 = e.startAngle ?? 0;
  const raw = (e.endAngle ?? TAU) - t0;
  const full = Math.abs(raw) >= TAU * 0.999 || Math.abs(raw) < 1e-9;
  let sweep = raw;
  if (sweep <= 1e-9) sweep += TAU;
  const r = Math.hypot(ux, uy);
  const step = Math.min(Math.PI / 12, Math.max(0.04, 2 * Math.acos(Math.max(-1, Math.min(1, 1 - 0.05 / Math.max(r, 1e-6))))));
  const n = Math.max(4, Math.ceil(sweep / step));
  const pts = [];
  for (let i = 0; i <= n; i++) {
    const t = t0 + (sweep * i) / n;
    pts.push([c[0] + ux * Math.cos(t) + vx * Math.sin(t), c[1] + uy * Math.cos(t) + vy * Math.sin(t)]);
  }
  return { pts, full };
}

/* ------------------------------------------------------------------ */
/* DXF traversal                                                       */
/* ------------------------------------------------------------------ */

const IDENTITY = { a: 1, b: 0, c: 0, d: 1, e: 0, f: 0 };

function matMul(m, n) {
  return {
    a: m.a * n.a + m.c * n.b,
    b: m.b * n.a + m.d * n.b,
    c: m.a * n.c + m.c * n.d,
    d: m.b * n.c + m.d * n.d,
    e: m.a * n.e + m.c * n.f + m.e,
    f: m.b * n.e + m.d * n.f + m.f,
  };
}

const applyMat = (m, p) => [m.a * p.x + m.c * p.y + m.e, m.b * p.x + m.d * p.y + m.f];

const UNIT_SCALE = { 1: 25.4, 2: 304.8, 4: 1, 5: 10, 6: 1000, 7: 1000, 8: 25.4e-6, 9: 0.0254, 10: 914.4 };

/**
 * Extract closed contours from DXF text.
 * Returns loops with nesting depth, and a shape list (outer + holes) in mm.
 */
export function extractProfile(dxfText, options = {}) {
  const parser = new DxfParser();
  const dxf = parser.parseSync(dxfText);
  if (!dxf) throw new Error('DXF 解析失败');

  const insUnits = dxf.header?.$INSUNITS ?? 0;
  const unitScale = options.unitScale ?? UNIT_SCALE[insUnits] ?? 1;
  const entities = dxf.entities ?? [];
  const blocks = dxf.blocks ?? {};

  const loops = [];
  const openSegments = [];
  const stats = { entities: entities.length, types: {}, expanded: 0, skipped: 0 };

  const addLoop = (points) => {
    const pts = cleanLoop(points);
    if (pts.length < 3) return;
    const a = signedArea(pts);
    if (Math.abs(a) < 0.2) return;
    loops.push({ points: pts, area: a });
  };

  const addPolyline = (verts, closed, transform) => {
    if (!verts || verts.length < 2) return;
    const pts = [];
    for (let i = 0; i < verts.length; i++) {
      const v = verts[i];
      const p = applyMat(transform, v);
      pts.push(p);
      const isLast = i === verts.length - 1;
      if (!isLast || closed) {
        const next = verts[(i + 1) % verts.length];
        const q = applyMat(transform, next);
        if (v.bulge) pts.push(...bulgePoints(p, q, v.bulge));
      }
    }
    if (closed) addLoop(pts);
    else {
      for (let i = 0; i < pts.length - 1; i++) openSegments.push([...pts[i], ...pts[i + 1]]);
    }
  };

  const addArc = (e, m) => {
    const c = applyMat(m, e.center);
    const scale = Math.hypot(m.a, m.b);
    const rot = Math.atan2(m.b, m.a);
    const pts = arcToPoints(c[0], c[1], e.radius * scale, e.startAngle + rot, e.endAngle + rot);
    for (let i = 0; i < pts.length - 1; i++) openSegments.push([...pts[i], ...pts[i + 1]]);
  };

  const addCircle = (e, m) => {
    const c = applyMat(m, e.center);
    const scale = Math.hypot(m.a, m.b);
    const pts = arcToPoints(c[0], c[1], e.radius * scale, 0, TAU);
    pts.pop();
    addLoop(pts);
  };

  const visit = (list, m, depth) => {
    for (const e of list) {
      stats.types[e.type] = (stats.types[e.type] || 0) + 1;
      switch (e.type) {
        case 'LWPOLYLINE':
        case 'POLYLINE': {
          const closed = e.shape === true || (e.type === 'POLYLINE' && e.shape === true);
          addPolyline(e.vertices ?? [], closed, m);
          break;
        }
        case 'LINE': {
          // dxf-parser stores a LINE as `vertices: [start, end]`, NOT start/end.
          // Reading start/end silently discarded every LINE, which is why drawings whose
          // outlines are made of LINEs (i.e. anything EXPLODE-d out of a Region) came back empty.
          const vs = e.vertices;
          const a = (vs && vs.length >= 2) ? vs[0] : e.start;
          const b = (vs && vs.length >= 2) ? vs[1] : e.end;
          if (!a || !b) break;
          const p = applyMat(m, a), q = applyMat(m, b);
          openSegments.push([p[0], p[1], q[0], q[1]]);
          break;
        }
        case 'ARC':
          addArc(e, m);
          break;
        case 'SPLINE': {
          const cps = e.controlPoints?.length >= 2 ? e.controlPoints : (e.fitPoints ?? []);
          if (cps.length < 2) { stats.skipped++; break; }
          const pts = splineToPoints(cps.map((v) => [v.x, v.y]), e.knotValues, e.degreeOfSplineCurve ?? 3)
            .map((p) => applyMat(m, { x: p[0], y: p[1] }));
          if (e.closed === true) addLoop(pts);
          else for (let i = 0; i < pts.length - 1; i++) openSegments.push([pts[i][0], pts[i][1], pts[i + 1][0], pts[i + 1][1]]);
          break;
        }
        case 'ELLIPSE': {
          const { pts, full } = ellipseToPoints(e, m);
          if (full) {
            pts.pop();
            addLoop(pts);
          } else {
            for (let i = 0; i < pts.length - 1; i++) openSegments.push([pts[i][0], pts[i][1], pts[i + 1][0], pts[i + 1][1]]);
          }
          break;
        }
        case 'CIRCLE':
          addCircle(e, m);
          break;
        case 'INSERT': {
          const block = blocks[e.name];
          if (!block || depth > 6) break;
          const p = e.position ?? { x: 0, y: 0 };
          const rot = (e.rotation ?? 0) * (Math.PI / 180);
          const sx = e.xScale ?? 1, sy = e.yScale ?? 1;
          const base = block.position ?? { x: 0, y: 0 };
          const local = matMul(
            { a: 1, b: 0, c: 0, d: 1, e: p.x, f: p.y },
            matMul(
              { a: Math.cos(rot), b: Math.sin(rot), c: -Math.sin(rot), d: Math.cos(rot), e: 0, f: 0 },
              matMul({ a: sx, b: 0, c: 0, d: sy, e: 0, f: 0 }, { a: 1, b: 0, c: 0, d: 1, e: -base.x, f: -base.y })
            )
          );
          visit(block.entities ?? [], matMul(m, local), depth + 1);
          stats.expanded++;
          break;
        }
        default:
          stats.skipped++;
      }
    }
  };

  visit(entities, IDENTITY, 0);

  /* ---- stitch open segments into closed loops ---- */
  const tol = options.joinTolerance ?? 0.05;
  const keyOf = (x, y) => `${Math.round(x / tol)}:${Math.round(y / tol)}`;
  const endpointMap = new Map();
  openSegments.forEach((s, i) => {
    for (const [x, y] of [[s[0], s[1]], [s[2], s[3]]]) {
      const k = keyOf(x, y);
      if (!endpointMap.has(k)) endpointMap.set(k, []);
      if (!endpointMap.get(k).includes(i)) endpointMap.get(k).push(i);
    }
  });

  /* Node degree census. A junction where only ONE segment ends (degree 1) is a genuine
   * dangling end: the outline is broken there and no amount of stitching will close it.
   * Exploded CAD outlines normally have ZERO of these, so this number is the clearest
   * signal that a file is fragmented detail rather than a profile. */
  let dangling = 0;
  for (const [, incident] of endpointMap) if (incident.length === 1) dangling++;

  const used = new Array(openSegments.length).fill(false);
  let stitched = 0;
  for (let i = 0; i < openSegments.length; i++) {
    if (used[i]) continue;
    used[i] = true;
    const s0 = openSegments[i];
    const pts = [[s0[0], s0[1]], [s0[2], s0[3]]];
    const startKey = keyOf(s0[0], s0[1]);
    let endKey = keyOf(s0[2], s0[3]);
    let guard = 0;
    while (endKey !== startKey && guard++ < openSegments.length) {
      const candidates = (endpointMap.get(endKey) ?? []).filter((j) => !used[j]);
      if (!candidates.length) break;
      const j = candidates[0];
      used[j] = true;
      const s = openSegments[j];
      if (keyOf(s[0], s[1]) === endKey) {
        pts.push([s[2], s[3]]);
        endKey = keyOf(s[2], s[3]);
      } else {
        pts.push([s[0], s[1]]);
        endKey = keyOf(s[0], s[1]);
      }
    }
    if (endKey === startKey && pts.length >= 3) {
      addLoop(pts);
      stitched++;
    }
  }

  /* ---- scale to mm + dedupe ---- */
  const scaled = [];
  const seen = new Set();
  for (const loop of loops) {
    const pts = loop.points.map(([x, y]) => [x * unitScale, y * unitScale]);
    const a = signedArea(pts);
    let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
    for (const [x, y] of pts) {
      minX = Math.min(minX, x); maxX = Math.max(maxX, x);
      minY = Math.min(minY, y); maxY = Math.max(maxY, y);
    }
    const sig = [a, minX, minY, maxX, maxY].map((v) => Math.round(v * 20) / 20).join('|');
    if (seen.has(sig)) continue;
    seen.add(sig);
    scaled.push({ points: pts, area: a, bbox: [minX, minY, maxX, maxY] });
  }

  /* ---- nesting ---- */
  const withDepth = scaled.map((loop, i) => {
    let depth = 0;
    let parent = -1;
    for (let j = 0; j < scaled.length; j++) {
      if (i === j) continue;
      if (pointInPolygon(loop.points[0], scaled[j].points)) {
        depth++;
        if (parent < 0 || Math.abs(scaled[j].area) < Math.abs(scaled[parent].area)) parent = j;
      }
    }
    return { ...loop, depth, parent };
  });

  const shapes = [];
  for (let i = 0; i < withDepth.length; i++) {
    const loop = withDepth[i];
    if (loop.depth % 2 !== 0) continue;
    const holes = [];
    for (let j = 0; j < withDepth.length; j++) {
      const h = withDepth[j];
      if (h.depth === loop.depth + 1 && h.parent === i) {
        holes.push(h.points);
      }
    }
    const outer = signedArea(loop.points) < 0 ? [...loop.points].reverse() : loop.points;
    const holePts = holes.map((h) => (signedArea(h) > 0 ? [...h].reverse() : h));
    shapes.push({
      outer,
      holes: holePts,
      area: Math.abs(loop.area),
      bbox: loop.bbox,
      depth: loop.depth,
    });
  }
  shapes.sort((a, b) => b.area - a.area);

  const bbox = scaled.reduce(
    (acc, l) => [
      Math.min(acc[0], l.bbox[0]), Math.min(acc[1], l.bbox[1]),
      Math.max(acc[2], l.bbox[2]), Math.max(acc[3], l.bbox[3]),
    ],
    [Infinity, Infinity, -Infinity, -Infinity]
  );

  return {
    shapes,
    loops: withDepth,
    bbox,
    units: insUnits,
    unitScale,
    stats: {
      ...stats,
      loops: loops.length,
      stitched,
      segments: openSegments.length,
      dangling,
      usedEntities: (dxf.entities ?? []).length,
    },
  };
}

export const formatLength = (mm) => (mm >= 1000 ? `${(mm / 1000).toFixed(2)} m` : `${mm.toFixed(1)} mm`);
