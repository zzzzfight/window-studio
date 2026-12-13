import * as THREE from 'three';

/**
 * Geometry conventions for a member (all section values in mm):
 *   - the section is centred on the local origin (x/y)
 *   - extrusion runs along local Z, centred on the origin (z in [-L/2, +L/2])
 *   - the member's Object3D carries scale 0.001 so the scene works in metres
 */

/** Centre of the section bbox. */
export function sectionCenter(profile) {
  const [minX, minY, maxX, maxY] = profile.bbox;
  return { cx: (minX + maxX) / 2, cy: (minY + maxY) / 2 };
}

/** Convert one extracted shape into a THREE.Shape with holes, centred on the origin. */
export function toThreeShape(shape, center) {
  const s = new THREE.Shape(shape.outer.map(([x, y]) => new THREE.Vector2(x - center.cx, y - center.cy)));
  for (const hole of shape.holes) {
    s.holes.push(new THREE.Path(hole.map(([x, y]) => new THREE.Vector2(x - center.cx, y - center.cy))));
  }
  return s;
}

/**
 * Extruded geometry for one shape of a profile, in mm, centred on the origin.
 *
 * `cut` (optional) tilts the +Z end face, `cutBot` (optional) tilts the −Z end
 * face; both take `{ angle, dir, pivot }` in degrees (pivot in mm):
 *   angle — how far the end face leans away from square (negative leans the other way)
 *   dir   — the in-section direction the face leans towards, 0 = +X
 *   pivot — where the cutting plane meets the square end face, measured along the
 *           tilt direction from the section centre (default 0). pivot = 0 cuts
 *           half the end face; pivot = ±(half the section) swings the plane to the
 *           section edge and cuts the whole face, which is a true mitre.
 * The member's overall length never changes. angle = 0 is the plain straight bar.
 */
export function extrudeShape(shape, profile, length, cut = null, cutBot = null) {
  const angle = cut ? Number(cut.angle) || 0 : 0;
  if (Math.abs(angle) < 1e-6 && !hasCut(cutBot)) {
    const geo = new THREE.ExtrudeGeometry(toThreeShape(shape, sectionCenter(profile)), {
      depth: length,
      bevelEnabled: false,
      steps: 1,
      curveSegments: 1,
    });
    geo.translate(0, 0, -length / 2);
    const conforming = makeConforming(geo);
    conforming.computeVertexNormals();
    if (conforming !== geo) geo.dispose();
    return conforming;
  }

  const conforming = makeConforming(obliqueExtrude(shape, profile, length, cut, cutBot));
  conforming.computeVertexNormals();
  return conforming;
}

/* ------------------------------------------------------------------ */
/* oblique (mitre) end cut                                             */
/* ------------------------------------------------------------------ */

/** Largest tilt we allow; beyond this the end face degenerates. */
export const MAX_CUT_ANGLE = 80;

export function clampCutAngle(deg) {
  const n = Number(deg);
  if (!Number.isFinite(n)) return 0;
  return Math.max(-MAX_CUT_ANGLE, Math.min(MAX_CUT_ANGLE, n));
}

/** Shorthand for "a fresh, square-cut bar of this length". */
export function squareCut() {
  return { angle: 0, dir: 0 };
}

/** A cut is only worth a custom mesh when it actually leans. */
export function hasCut(cut) {
  return !!cut && Math.abs(clampCutAngle(cut.angle)) > 1e-6;
}

function ringArea(ring) {
  let a = 0;
  for (let i = 0; i < ring.length; i++) {
    const p = ring[i], q = ring[(i + 1) % ring.length];
    a += p[0] * q[1] - q[0] * p[1];
  }
  return a / 2;
}

/** First moments of a ring: [area, ∫x dA, ∫y dA]. Holes contribute negative area. */
function ringMoments(ring) {
  let a = 0, mx = 0, my = 0;
  for (let i = 0; i < ring.length; i++) {
    const p = ring[i], q = ring[(i + 1) % ring.length];
    const cross = p[0] * q[1] - q[0] * p[1];
    a += cross;
    mx += (p[0] + q[0]) * cross;
    my += (p[1] + q[1]) * cross;
  }
  return [a / 2, mx / 6, my / 6];
}

function dedupeRing(ring, eps = 1e-7) {
  const out = [];
  for (const p of ring) {
    const last = out[out.length - 1];
    if (!last || Math.hypot(p[0] - last[0], p[1] - last[1]) > eps) out.push(p);
  }
  while (out.length > 1) {
    const a = out[0], b = out[out.length - 1];
    if (Math.hypot(a[0] - b[0], a[1] - b[1]) > eps) break;
    out.pop();
  }
  return out;
}

/**
 * Sutherland–Hodgman clip of one closed ring against the half-plane
 * `sign * s(point) <= 0`. A half-plane is convex, so clipping the outer ring and
 * every hole ring independently yields a valid polygon-with-holes.
 */
export function clipRing(ring, s, sign) {
  const n = ring.length;
  const out = [];
  for (let i = 0; i < n; i++) {
    const p = ring[i], q = ring[(i + 1) % n];
    const sp = sign * s(p), sq = sign * s(q);
    const pin = sp <= 0, qin = sq <= 0;
    if (pin) out.push(p);
    if (pin !== qin) {
      const denom = sp - sq;
      if (Math.abs(denom) > 1e-12) {
        const t = sp / denom;
        out.push([p[0] + (q[0] - p[0]) * t, p[1] + (q[1] - p[1]) * t]);
      }
    }
  }
  return dedupeRing(out);
}

/** Section rings centred on the section centre, wound CCW, outer first. */
function centredRings(shape, profile) {
  const { cx, cy } = sectionCenter(profile);
  return [shape.outer, ...(shape.holes || [])]
    .map((r) => {
      const local = dedupeRing(r.map(([x, y]) => [x - cx, y - cy]));
      return ringArea(local) < 0 ? [...local].reverse() : local;
    })
    .filter((r) => r.length >= 3);
}

/**
 * Section-space description of one end's mitre cut, shared by the mesh builder
 * and the readouts. `end = +1` cuts the +Z face, `end = -1` the -Z face.
 *
 * The cutting plane passes through the point `s = 0` of the square end face and
 * leans by `angle`, so `pivot` slides the seam across the section: with pivot 0
 * the seam sits at the section centre (half the face is cut), with pivot = ±(half
 * the section) it sits on a section edge and the whole face becomes the plane.
 */
function cutFrame(rings, length, cut, end = 1) {
  const angle = clampCutAngle(cut.angle);
  const t = Math.tan(THREE.MathUtils.degToRad(angle));
  const dir = THREE.MathUtils.degToRad(Number(cut.dir) || 0);
  const ux = Math.cos(dir), uy = Math.sin(dir);
  const zTop = length / 2, zBot = -length / 2;
  const pivot = Number(cut.pivot) || 0;

  const s = ([x, y]) => x * ux + y * uy - pivot;   // signed distance from the pivot
  const plane = (p) => (end > 0 ? zTop - t * s(p) : zBot + t * s(p));
  const cap = (p) => (end > 0 ? Math.min(zTop, plane(p)) : Math.max(zBot, plane(p)));
  const sign = t >= 0 ? 1 : -1;                    // which half stays on the square face
  const flatZ = end > 0 ? zTop : zBot;

  const flatRings = rings.map((r) => clipRing(r, s, sign));
  const tiltRings = rings.map((r) => clipRing(r, s, -sign));

  const tn = Math.hypot(t, 1);
  const tiltNormal = end > 0
    ? [(t * ux) / tn, (t * uy) / tn, 1 / tn]
    : [(t * ux) / tn, (t * uy) / tn, -1 / tn];

  return {
    rings, ux, uy, t, angle, pivot, sign, end, zTop, zBot, s, plane, cap,
    flatZ, flatRings, tiltRings, tiltNormal,
    flatLift: ([x, y]) => [x, y, flatZ],
    tiltLift: ([x, y]) => [x, y, plane([x, y])],
  };
}

/**
 * Build the mitred bar as explicit caps + walls.
 *
 * `cut` shapes the +Z end face and `cutBot` the -Z end face; either may be null.
 * Each cut leaves one half of the section on the square end face and replaces
 * the other half with the cutting plane; the two meet exactly on the seam, so
 * the surface stays closed. A pivot on a section edge leaves nothing square and
 * turns the whole face into the plane, which is how a mitred frame corner is cut.
 * Cap triangles are wound by comparing their own normal with the known outward
 * direction, which keeps the result consistently oriented regardless of how
 * earcut orders its output.
 */
function obliqueExtrude(shape, profile, length, cut, cutBot = null) {
  const rings = centredRings(shape, profile);
  if (!rings.length) return new THREE.BufferGeometry();

  const top = hasCut(cut) ? cutFrame(rings, length, cut, 1) : null;
  const bot = hasCut(cutBot) ? cutFrame(rings, length, cutBot, -1) : null;
  const zTop = length / 2, zBot = -length / 2;
  const topZ = (p) => (top ? top.cap(p) : zTop);
  const botZ = (p) => (bot ? bot.cap(p) : zBot);

  const positions = [];
  const push = (a, b, c, want) => {
    const nx = (b[1] - a[1]) * (c[2] - a[2]) - (b[2] - a[2]) * (c[1] - a[1]);
    const ny = (b[2] - a[2]) * (c[0] - a[0]) - (b[0] - a[0]) * (c[2] - a[2]);
    const nz = (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);
    const tri = nx * want[0] + ny * want[1] + nz * want[2] < 0 ? [a, c, b] : [a, b, c];
    for (const v of tri) positions.push(v[0], v[1], v[2]);
  };

  const emitCap = (outer, holes, lift, want) => {
    if (!outer || outer.length < 3) return;
    const pts = [...outer, ...holes.flat()];
    const faces = THREE.ShapeUtils.triangulateShape(
      outer.map(([x, y]) => new THREE.Vector2(x, y)),
      holes.map((h) => h.map(([x, y]) => new THREE.Vector2(x, y)))
    );
    for (const fa of faces) {
      const [i, j, k] = fa;
      push(lift(pts[i]), lift(pts[j]), lift(pts[k]), want);
    }
  };

  // --- caps ---------------------------------------------------------
  if (top) {
    emitCap(top.flatRings[0], top.flatRings.slice(1), top.flatLift, [0, 0, 1]);
    emitCap(top.tiltRings[0], top.tiltRings.slice(1), top.tiltLift, top.tiltNormal);
  } else {
    emitCap(rings[0], rings.slice(1), ([x, y]) => [x, y, zTop], [0, 0, 1]);
  }
  if (bot) {
    emitCap(bot.flatRings[0], bot.flatRings.slice(1), bot.flatLift, [0, 0, -1]);
    emitCap(bot.tiltRings[0], bot.tiltRings.slice(1), bot.tiltLift, bot.tiltNormal);
  } else {
    emitCap(rings[0], rings.slice(1), ([x, y]) => [x, y, zBot], [0, 0, -1]);
  }

  // --- side walls ---------------------------------------------------
  const seams = [];
  if (top) seams.push((p) => top.sign * top.s(p));
  if (bot) seams.push((p) => bot.sign * bot.s(p));

  rings.forEach((ring, ri) => {
    const isHole = ri > 0;
    const n = ring.length;
    for (let i = 0; i < n; i++) {
      const p = ring[i], q = ring[(i + 1) % n];
      const dx = q[0] - p[0], dy = q[1] - p[1];
      const len = Math.hypot(dx, dy);
      if (len < 1e-9) continue;
      let nx = dy / len, ny = -dx / len;
      if (isHole) { nx = -nx; ny = -ny; }
      const want = [nx, ny, 0];

      // Split the edge where it crosses a seam so caps, walls and the square
      // part all share the same vertices.
      const ts = [0, 1];
      for (const f of seams) {
        const sp = f(p), sq = f(q);
        if ((sp <= 0) !== (sq <= 0)) {
          const denom = sp - sq;
          if (Math.abs(denom) > 1e-12) ts.push(sp / denom);
        }
      }
      ts.sort((a, b) => a - b);

      for (let k = 0; k + 1 < ts.length; k++) {
        const ta = ts[k], tb = ts[k + 1];
        if (tb - ta < 1e-9) continue;
        const a = [p[0] + dx * ta, p[1] + dy * ta];
        const b = [p[0] + dx * tb, p[1] + dy * tb];
        const a0 = [a[0], a[1], botZ(a)], b0 = [b[0], b[1], botZ(b)];
        const a1 = [a[0], a[1], topZ(a)], b1 = [b[0], b[1], topZ(b)];
        if (Math.abs(a1[2] - a0[2]) < 1e-9 && Math.abs(b1[2] - b0[2]) < 1e-9) continue;
        push(a0, b0, b1, want);
        push(a0, b1, a1, want);
      }
    }
  });

  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.Float32BufferAttribute(positions, 3));
  geo.computeBoundingBox();
  geo.computeBoundingSphere();
  return geo;
}

/**
 * Exact volume of a mitred bar in mm³, from the section's first moment about the
 * seam. `cut` removes a wedge from the +Z end face and `cutBot` from the -Z one.
 * Used by tests and by the readout, independent of the mesh.
 */
export function cutVolume(shape, profile, length, cut, cutBot = null) {
  const rings = centredRings(shape, profile);
  const net = Math.abs(rings.reduce((sum, r) => sum + ringArea(r), 0));
  const total = net * length;

  let removed = 0;
  for (const [c, end] of [[cut, 1], [cutBot, -1]]) {
    if (!hasCut(c)) continue;
    const f = cutFrame(rings, length, c, end);
    let area = 0, mx = 0, my = 0;
    f.rings.forEach((ring) => {
      const clipped = clipRing(ring, f.s, -f.sign); // the tilted part
      if (clipped.length < 3) return;
      const [a, x, y] = ringMoments(clipped);
      area += a;
      mx += x;
      my += y;
    });
    // wedge sliced off that end face, integrated over the tilted half
    removed += f.t * (f.ux * mx + f.uy * my - f.pivot * area);
  }
  return total - removed;
}

/* ------------------------------------------------------------------ */
/* mesh cleanup                                                        */
/* ------------------------------------------------------------------ */

function distanceToSegment(p, a, b) {
  const abx = b[0] - a[0], aby = b[1] - a[1], abz = b[2] - a[2];
  const len2 = abx * abx + aby * aby + abz * abz;
  if (len2 === 0) return Math.hypot(p[0] - a[0], p[1] - a[1], p[2] - a[2]);
  let t = ((p[0] - a[0]) * abx + (p[1] - a[1]) * aby + (p[2] - a[2]) * abz) / len2;
  t = Math.max(0, Math.min(1, t));
  return Math.hypot(p[0] - (a[0] + abx * t), p[1] - (a[1] + aby * t), p[2] - (a[2] + abz * t));
}

/**
 * Remove T-junctions from a non-indexed geometry.
 *
 * ExtrudeGeometry triangulates the end caps with earcut, which may emit a long
 * edge that passes through vertices used by neighbouring triangles (collinear
 * chamber walls trigger this). The surface has no gaps and the area is exact,
 * but such meshes are not edge-manifold, which strict STL/CAD importers dislike.
 *
 * Splitting a triangle at a vertex lying on one of its edges is area-preserving,
 * so this only makes the mesh conforming.
 */
export function makeConforming(geometry, { eps = 1e-4, maxTriangles = 20000, maxPasses = 8 } = {}) {
  const pos = geometry.attributes.position;
  if (!pos) return geometry;
  const triangleCount = Math.floor(pos.count / 3);
  if (triangleCount === 0 || triangleCount > maxTriangles) return geometry;

  const unique = [];
  const lookup = new Map();
  const vertexId = (x, y, z) => {
    const k = `${Math.round(x / eps)},${Math.round(y / eps)},${Math.round(z / eps)}`;
    let id = lookup.get(k);
    if (id === undefined) {
      id = unique.length;
      unique.push([x, y, z]);
      lookup.set(k, id);
    }
    return id;
  };

  let tris = [];
  for (let i = 0; i < pos.count; i += 3) {
    tris.push([
      vertexId(pos.getX(i), pos.getY(i), pos.getZ(i)),
      vertexId(pos.getX(i + 1), pos.getY(i + 1), pos.getZ(i + 1)),
      vertexId(pos.getX(i + 2), pos.getY(i + 2), pos.getZ(i + 2)),
    ]);
  }

  // Nothing to do when the mesh is already closed and manifold.
  //
  // A T-junction is always visible as an open edge: one patch spans A-B while
  // the other walks A-V-B, so A-B, A-V and V-B each end up used by a single
  // triangle. (A vertex where two closed cones touch is a non-manifold *vertex*
  // with every edge still paired -- but there is no edge to split there, so this
  // pass would find nothing anyway.) Vertices were welded above, so coincident
  // duplicates from two patches are already merged by this point.
  //
  // This is not just an optimisation: the search below is vertices x triangles,
  // and on samples/85___TMP.wsasset.json (1088 welded vertices, 2180 triangles)
  // it burned 1374ms of the 1400ms load finding 12 candidates that were all
  // false positives.
  const edgeKey = (u, v) => (u < v ? `${u}|${v}` : `${v}|${u}`);
  const edgeCount = new Map();
  for (const t of tris) {
    for (let k = 0; k < 3; k++) {
      const e = edgeKey(t[k], t[(k + 1) % 3]);
      edgeCount.set(e, (edgeCount.get(e) || 0) + 1);
    }
  }
  let openEdges = 0;
  let nonManifoldEdges = 0;
  for (const n of edgeCount.values()) {
    if (n === 1) openEdges++;
    else if (n > 2) nonManifoldEdges++;
  }
  if (openEdges === 0 && nonManifoldEdges === 0) return geometry;

  // Sliver test. A vertex lying on edge A-B is a genuine T-junction only if the
  // mesh has not already split that edge at that very vertex. earcut sometimes
  // emits a near-zero-area triangle (A,V,B) across a run of near-collinear
  // boundary points -- V is then already a cap vertex, and cutting the big
  // triangle (A,B,X) at V makes A-V and V-B appear three times each while A-B
  // survives once. Measured on samples/85___TMP.wsasset.json: 12 such false
  // positives turned a perfectly manifold mesh (2180 tris, 0 open, 0
  // non-manifold) into 12 open / 24 non-manifold -- exactly 1 + 2 per bad cut.
  //
  // Testing the edge *pair* A-V and V-B is too blunt: samples/demo-85.dxf has
  // both of those edges without ever forming face (A,V,B), and skipping there
  // leaves 9 open edges where the cut used to reach 0. What separates the two
  // cases is the face, so look for the face.
  const triKey = (a, b, c) => [a, b, c].sort((x, y) => x - y).join('|');
  const faces = new Set();
  for (const t of tris) faces.add(triKey(t[0], t[1], t[2]));

  let splits = 0;
  for (let pass = 0; pass < maxPasses; pass++) {
    const next = [];
    let changed = false;
    for (const t of tris) {
      let done = false;
      for (let k = 0; k < 3 && !done; k++) {
        const ia = t[k], ib = t[(k + 1) % 3], ic = t[(k + 2) % 3];
        const a = unique[ia], b = unique[ib];
        for (let vi = 0; vi < unique.length; vi++) {
          if (vi === ia || vi === ib || vi === ic) continue;
          if (faces.has(triKey(ia, vi, ib))) continue;
          if (distanceToSegment(unique[vi], a, b) <= eps) {
            next.push([ia, vi, ic], [vi, ib, ic]);
            changed = true;
            splits++;
            done = true;
            break;
          }
        }
      }
      if (!done) next.push(t);
    }
    tris = next;
    if (!changed) break;
  }

  if (!splits) return geometry;

  const out = new Float32Array(tris.length * 9);
  let o = 0;
  for (const [a, b, c] of tris) {
    for (const id of [a, b, c]) {
      const v = unique[id];
      out[o++] = v[0];
      out[o++] = v[1];
      out[o++] = v[2];
    }
  }
  const cleaned = new THREE.BufferGeometry();
  cleaned.setAttribute('position', new THREE.BufferAttribute(out, 3));
  cleaned.computeBoundingBox();
  cleaned.computeBoundingSphere();
  cleaned.userData.conformedSplits = splits;
  return cleaned;
}

/**
 * Split a bar's triangles into "cap" faces (normal along the bar axis) and
 * "wall" faces (normal perpendicular to it).
 *
 * Why this exists instead of `geometry.groups`: `ExtrudeGeometry` tags its two
 * material groups (0 = lids, 1 = side walls), but `makeConforming()` rebuilds the
 * geometry with a position attribute only, so those groups are gone by the time
 * the mesh is built. Splitting by normal works on any mesh, including one that
 * has been through CSG, and it is the same rule the asset contract records:
 * `|nz| > eps` -> section face, otherwise -> elevation face. A mitred end face is
 * tilted (~0.707 for 45°) and is deliberately counted as a section face.
 *
 * Runs in mm, before the Object3D's 0.001 scale, so only the *direction* of the
 * normal matters here. Degenerate triangles are dropped; they have no area.
 *
 * Returns `{ caps, walls, capTris, wallTris }`; an empty half is `null`.
 */
export function splitFacesByNormal(geometry, { eps = 1e-3 } = {}) {
  const empty = { caps: null, walls: null, capTris: 0, wallTris: 0, degenerate: 0 };
  if (!geometry || !geometry.attributes || !geometry.attributes.position) return empty;

  const src = geometry.index ? geometry.toNonIndexed() : geometry;
  const pos = src.attributes.position;
  const triCount = Math.floor(pos.count / 3);
  if (triCount === 0) return empty;

  const capXYZ = [];
  const wallXYZ = [];
  let degenerate = 0;
  const a = new THREE.Vector3();
  const b = new THREE.Vector3();
  const c = new THREE.Vector3();
  const ab = new THREE.Vector3();
  const ac = new THREE.Vector3();
  const n = new THREE.Vector3();

  for (let t = 0; t < triCount; t++) {
    const i = t * 3;
    a.fromBufferAttribute(pos, i);
    b.fromBufferAttribute(pos, i + 1);
    c.fromBufferAttribute(pos, i + 2);
    ab.subVectors(b, a);
    ac.subVectors(c, a);
    n.crossVectors(ab, ac);
    const len = n.length();
    if (len < 1e-12) { degenerate++; continue; }
    const out = Math.abs(n.z / len) > eps ? capXYZ : wallXYZ;
    out.push(a.x, a.y, a.z, b.x, b.y, b.z, c.x, c.y, c.z);
  }

  const build = (arr) => {
    if (arr.length === 0) return null;
    const g = new THREE.BufferGeometry();
    g.setAttribute('position', new THREE.BufferAttribute(new Float32Array(arr), 3));
    g.computeVertexNormals();
    g.computeBoundingBox();
    g.computeBoundingSphere();
    return g;
  };

  return {
    caps: build(capXYZ),
    walls: build(wallXYZ),
    capTris: capXYZ.length / 9,
    wallTris: wallXYZ.length / 9,
    degenerate,
  };
}

/**
 * Apply a member's placement to its Object3D.
 * Order of Object3D's matrix is T·R·S, so the mm->m scale happens first and the
 * rotation pivots around the member's own centre.
 */
export function syncMemberTransform(object3D, member) {
  object3D.position.set(member.px * 0.001, member.py * 0.001, member.pz * 0.001);
  object3D.rotation.set(
    THREE.MathUtils.degToRad(member.rx),
    THREE.MathUtils.degToRad(member.ry),
    THREE.MathUtils.degToRad(member.rz)
  );
  object3D.scale.setScalar(0.001);
  object3D.updateMatrixWorld(true);
  return object3D;
}

/** Axis-aligned world box of a member's geometry (metres), without touching a scene. */
export function memberWorldBox(member, length = member.length) {
  const probe = new THREE.Group();
  for (const shape of member.profile.shapes) {
    probe.add(new THREE.Mesh(extrudeShape(shape, member.profile, length, member.cut ?? null, member.cutBot ?? null)));
  }
  syncMemberTransform(probe, member);
  return new THREE.Box3().setFromObject(probe);
}
