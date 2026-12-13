import * as THREE from 'three';

/**
 * Axis-constrained transform gizmo.
 *
 *   - Translation: three arrows along the WORLD X / Y / Z axes. A drag can only
 *     move the member along the axis it grabbed ("三轴平移").
 *   - Rotation: three rings around the WORLD X / Y / Z axes, mounted at BOTH
 *     ENDS of the bar. A drag rotates the member about that axis THROUGH THAT
 *     ENDPOINT, so the bar swings like a physical piece of stock instead of
 *     spinning in place.
 *
 * The gizmo lives in the scene (not under the member), so it keeps a constant
 * apparent size and its axes stay world-aligned.
 */

const AXES = ['x', 'y', 'z'];
const AXIS_DIR = {
  x: new THREE.Vector3(1, 0, 0),
  y: new THREE.Vector3(0, 1, 0),
  z: new THREE.Vector3(0, 0, 1),
};
const COLORS = { x: 0xff5f5f, y: 0x5fe08a, z: 0x4da3ff };
const PIVOT_COLOR = 0xffd166;

const EPS = 1e-9;

/** Closest point parameter on the line (A + t*u) to the ray (O + s*v). */
function closestParamOnLine(A, u, O, v) {
  const w0 = new THREE.Vector3().subVectors(A, O);
  const b = u.dot(v);
  const denom = 1 - b * b;
  if (Math.abs(denom) < 1e-8) return null; // line parallel to the view ray
  const d = u.dot(w0);
  const e = v.dot(w0);
  return (b * e - d) / denom;
}

/** Intersect a ray with the plane through `point` with normal `normal`. */
function rayPlane(ray, point, normal) {
  const denom = ray.direction.dot(normal);
  if (Math.abs(denom) < 1e-6) return null;
  const t = new THREE.Vector3().subVectors(point, ray.origin).dot(normal) / denom;
  if (t < 0) return null;
  return ray.origin.clone().addScaledVector(ray.direction, t);
}

/** Signed angle from a to b about the unit axis n. */
function signedAngle(a, b, n) {
  const cross = new THREE.Vector3().crossVectors(a, b);
  return Math.atan2(cross.dot(n), a.dot(b));
}

export class TransformGizmo {
  /** @param {(member: object) => void} onChange called after each drag step */
  constructor(onChange) {
    this.onChange = onChange;
    this.root = new THREE.Group();
    this.root.visible = false;
    this.root.renderOrder = 900;
    this.member = null;
    this.drag = null;
    this.handles = [];
    this.pivots = [];
    this._build();
  }

  /* ---------------- construction ---------------- */

  _build() {
    const area = new THREE.MeshBasicMaterial({ transparent: true, opacity: 0.16, depthWrite: false });
    const pick = new THREE.MeshBasicMaterial({ transparent: true, opacity: 0, depthWrite: false });

    /* ---- translation arrows ---- */
    this.translateGroup = new THREE.Group();
    for (const axis of AXES) {
      const color = COLORS[axis];
      const solid = new THREE.MeshBasicMaterial({ color, depthTest: false, transparent: true });

      const shaft = new THREE.Mesh(new THREE.CylinderGeometry(0.012, 0.012, 0.62, 8), solid);
      shaft.position.y = 0.31;
      const head = new THREE.Mesh(new THREE.ConeGeometry(0.045, 0.16, 12), solid);
      head.position.y = 0.70;

      const group = new THREE.Group();
      group.add(shaft, head);
      group.userData.handle = { kind: 'translate', axis };
      group.traverse((o) => {
        o.userData.handle = { kind: 'translate', axis };
        o.renderOrder = 901;
      });
      this._orient(group, AXIS_DIR[axis]);
      this.translateGroup.add(group);

      // fat invisible proxy so the thin arrow is easy to grab
      const proxy = new THREE.Mesh(new THREE.CylinderGeometry(0.075, 0.075, 0.86, 6), pick);
      proxy.position.y = 0.36;
      proxy.userData.handle = { kind: 'translate', axis };
      this._orient(proxy, AXIS_DIR[axis]);
      this.translateGroup.add(proxy);

      // subtle plane hint at the arrow base
      const cap = new THREE.Mesh(new THREE.SphereGeometry(0.028, 10, 8), area);
      cap.userData.handle = { kind: 'translate', axis };
      this.translateGroup.add(cap);

      this.handles.push({ object: proxy, kind: 'translate', axis });
    }
    this.root.add(this.translateGroup);

    /* ---- rotation rings, one set per end of the bar ---- */
    this.rotateGroup = new THREE.Group();
    this.ringSets = [];
    for (const end of [-1, 1]) {
      const set = new THREE.Group();
      for (const axis of AXES) {
        const color = COLORS[axis];
        const solid = new THREE.MeshBasicMaterial({ color, depthTest: false, transparent: true, opacity: 0.95 });
        const ring = new THREE.Mesh(new THREE.TorusGeometry(0.42, 0.016, 8, 44, Math.PI * 1.55), solid);
        ring.renderOrder = 902;
        this._orientRing(ring, axis);
        ring.userData.handle = { kind: 'rotate', axis, end };

        const proxy = new THREE.Mesh(
          new THREE.TorusGeometry(0.42, 0.085, 6, 28, Math.PI * 1.55),
          pick
        );
        this._orientRing(proxy, axis);
        proxy.userData.handle = { kind: 'rotate', axis, end };

        set.add(ring, proxy);
        this.handles.push({ object: proxy, kind: 'rotate', axis, end });
      }

      // the pivot itself: a visual marker only, so clicking it never starts an
      // arbitrary-axis rotation
      const pivot = new THREE.Mesh(
        new THREE.SphereGeometry(0.05, 14, 10),
        new THREE.MeshBasicMaterial({ color: PIVOT_COLOR, depthTest: false, transparent: true })
      );
      pivot.renderOrder = 903;
      set.add(pivot);
      this.pivots.push(pivot);

      this.ringSets.push({ end, group: set });
      this.rotateGroup.add(set);
    }
    this.root.add(this.rotateGroup);
  }

  _orient(object, dir) {
    object.quaternion.setFromUnitVectors(new THREE.Vector3(0, 1, 0), dir.clone().normalize());
  }

  _orientRing(ring, axis) {
    // TorusGeometry lies in the XY plane (normal +Z)
    if (axis === 'x') ring.rotation.y = Math.PI / 2;
    else if (axis === 'y') ring.rotation.x = Math.PI / 2;
  }

  /* ---------------- attaching ---------------- */

  attach(member) {
    this.member = member;
    this.root.visible = !!member;
  }

  detach() {
    this.member = null;
    this.drag = null;
    this.root.visible = false;
  }

  /** World-space frame of the member: origin (m) + rotation matrix. */
  static frameOf(member) {
    const origin = new THREE.Vector3(member.px * 0.001, member.py * 0.001, member.pz * 0.001);
    const euler = new THREE.Euler(
      THREE.MathUtils.degToRad(member.rx),
      THREE.MathUtils.degToRad(member.ry),
      THREE.MathUtils.degToRad(member.rz),
      'XYZ'
    );
    const rotation = new THREE.Matrix4().makeRotationFromEuler(euler);
    return { origin, euler, rotation };
  }

  /** Endpoint of the bar in world space: end = -1 (start) or +1 (end) along local Z. */
  static endpointOf(member, end) {
    const { origin, rotation } = TransformGizmo.frameOf(member);
    const half = (member.length * 0.001) / 2;
    const local = new THREE.Vector3(0, 0, end * half).applyMatrix4(rotation);
    return origin.clone().add(local);
  }

  /** Place / scale the gizmo for the current member and camera. */
  update(camera) {
    if (!this.member) {
      this.root.visible = false;
      return;
    }
    const m = this.member;
    const { origin, rotation } = TransformGizmo.frameOf(m);
    this.root.position.copy(origin);
    this.root.quaternion.identity(); // world-aligned axes

    const dist = camera.position.distanceTo(origin);
    const scale = dist * Math.tan(THREE.MathUtils.degToRad(camera.fov) / 2) * 0.42;
    this.root.scale.setScalar(Math.max(scale, 1e-4));

    // rings must sit at the bar's ends, expressed in gizmo-local units
    const half = (m.length * 0.001) / 2;
    const localEnd = new THREE.Vector3(0, 0, half).applyMatrix4(rotation).divideScalar(this.root.scale.x);
    for (const { end, group } of this.ringSets) {
      group.position.copy(localEnd).multiplyScalar(end);
    }
    this.root.visible = true;
  }

  /* ---------------- picking ---------------- */

  /** Nearest handle under the ray, or null. */
  hitTest(raycaster) {
    if (!this.member) return null;
    const hits = raycaster.intersectObjects([this.translateGroup, this.rotateGroup], true);
    for (const hit of hits) {
      const handle = hit.object.userData.handle;
      if (handle) return { ...handle, point: hit.point.clone() };
    }
    return null;
  }

  /* ---------------- dragging ---------------- */

  /**
   * @returns {boolean} true when a drag actually started
   */
  beginDrag(handle, raycaster) {
    const m = this.member;
    if (!m) return false;
    const { origin, rotation, euler } = TransformGizmo.frameOf(m);
    const axis = AXIS_DIR[handle.axis];
    const start = { handle, p0: origin.clone(), euler0: euler.clone(), rotation0: rotation.clone(), axis };

    if (handle.kind === 'translate') {
      const t = closestParamOnLine(origin, axis, raycaster.ray.origin, raycaster.ray.direction);
      if (t === null) return false;
      start.t0 = t;
    } else {
      const pivot = TransformGizmo.endpointOf(m, handle.end);
      const hit = rayPlane(raycaster.ray, pivot, axis);
      if (!hit) return false;
      const v = hit.clone().sub(pivot);
      v.addScaledVector(axis, -v.dot(axis)); // project into the plane
      if (v.lengthSq() < EPS) return false;
      start.pivot = pivot;
      start.v0 = v.normalize();
    }

    this.drag = start;
    return true;
  }

  /**
   * Apply the drag for the current ray. `snap` (Alt held) quantises to 10 mm / 15°.
   * @returns {boolean} whether the member changed
   */
  dragTo(raycaster, { snap = false } = {}) {
    const d = this.drag;
    const m = this.member;
    if (!d || !m) return false;

    if (d.handle.kind === 'translate') {
      const t = closestParamOnLine(d.p0, d.axis, raycaster.ray.origin, raycaster.ray.direction);
      if (t === null) return false;
      let delta = t - d.t0;
      if (snap) delta = Math.round(delta / 0.01) * 0.01; // 10 mm
      const p = d.p0.clone().addScaledVector(d.axis, delta);
      m.px = p.x * 1000;
      m.py = p.y * 1000;
      m.pz = p.z * 1000;
    } else {
      const hit = rayPlane(raycaster.ray, d.pivot, d.axis);
      if (!hit) return false;
      const v = hit.clone().sub(d.pivot);
      v.addScaledVector(d.axis, -v.dot(d.axis));
      if (v.lengthSq() < EPS) return false;
      v.normalize();

      let angle = signedAngle(d.v0, v, d.axis);
      if (snap) angle = Math.round(angle / THREE.MathUtils.degToRad(15)) * THREE.MathUtils.degToRad(15);

      const rot = new THREE.Matrix4().makeRotationAxis(d.axis, angle);

      // position swings around the endpoint, orientation gains the rotation
      const p = d.p0.clone().sub(d.pivot).applyMatrix4(rot).add(d.pivot);
      m.px = p.x * 1000;
      m.py = p.y * 1000;
      m.pz = p.z * 1000;

      const composed = new THREE.Matrix4().multiplyMatrices(rot, d.rotation0);
      const euler = new THREE.Euler().setFromRotationMatrix(composed, 'XYZ');
      m.rx = THREE.MathUtils.radToDeg(euler.x);
      m.ry = THREE.MathUtils.radToDeg(euler.y);
      m.rz = THREE.MathUtils.radToDeg(euler.z);
    }

    this.onChange?.(m);
    return true;
  }

  endDrag() {
    const had = !!this.drag;
    this.drag = null;
    return had;
  }

  get isDragging() {
    return !!this.drag;
  }

  /** Temporarily hide the gizmo (e.g. while exporting). */
  setVisible(v) {
    this.visibleOverride = v;
    this.root.visible = v && !!this.member;
  }
}
