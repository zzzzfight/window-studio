/**
 * Surface finishes and the rule that decides what colour each *surface kind* of
 * an imported part gets.
 *
 * Pure data + pure functions: no DOM, no three.js, so `scripts/test-finish.mjs`
 * can check the rule offline and the same rule can be reused by the assembly
 * layer later.
 *
 * Two surface kinds matter on an extruded bar:
 *   - the elevation face (the long outside surface you see when the window is
 *     installed) — `color`;
 *   - the cross-section (the two cut / mitred ends) — `section*`.
 * They are genuinely different surfaces: a powder-coated profile shows paint on
 * the outside and bare alloy where it was sawn, which is why the section is
 * silver-white no matter how dark the coating is.
 */

/**
 * Bare alloy, seen on any cut end of an aluminium profile. Shared by every
 * preset that represents a coated or anodised aluminium finish.
 */
export const BARE_ALLOY = {
  sectionColor: 0xe9ecef,
  sectionMetalness: 0.85,
  sectionRoughness: 0.32,
};

/**
 * Finish presets. `color`/`metalness`/`roughness` describe the elevation face and
 * are also the fallback for a shape the CAD side gave no colour for. `section*`
 * overrides them for the cross-section; when a preset omits `sectionColor` the
 * face colour is used for both, i.e. a single-colour body.
 *
 * `swatch` is the CSS used by the material buttons and the member-list dots.
 */
export const MATERIALS = {
  aluminum: {
    label: '铝',
    hint: '阳极氧化亮银 — 立面镜面铝色，横截面裸铝',
    color: 0xc9cfd6,
    metalness: 0.92,
    roughness: 0.3,
    ...BARE_ALLOY,
    swatch: 'linear-gradient(135deg,#f2f5f8,#98a3ae)',
  },
  aluminumStd: {
    label: '铝常规',
    hint: '铝合金常规 — 立面喷涂灰 #75757f（取自实拍），横截面银白（裸铝本色）',
    // Face: the grey powder coat measured off the user's photo of the installed
    // window (red box sample: mean #75757f, median #76767e). Coated aluminium is
    // a dielectric, so it is nearly non-metallic and fairly matte.
    color: 0x75757f,
    metalness: 0.08,
    roughness: 0.55,
    ...BARE_ALLOY,
    swatch: 'linear-gradient(135deg,#eff1f4 0 32%,#75757f 32% 100%)',
  },
  champagne: {
    label: '香槟',
    color: 0xd9c49c,
    metalness: 0.85,
    roughness: 0.3,
    ...BARE_ALLOY,
    swatch: 'linear-gradient(135deg,#f4e3c2,#b99a63)',
  },
  white: {
    label: '白',
    color: 0xf1f2ee,
    metalness: 0.0,
    roughness: 0.5,
    ...BARE_ALLOY,
    swatch: 'linear-gradient(135deg,#ffffff,#d9dcd7)',
  },
  graphite: {
    label: '石墨',
    color: 0x3d444d,
    metalness: 0.75,
    roughness: 0.42,
    ...BARE_ALLOY,
    swatch: 'linear-gradient(135deg,#6b7480,#2b3139)',
  },
  wood: {
    label: '木',
    color: 0x8a5a33,
    metalness: 0.0,
    roughness: 0.72,
    ...BARE_ALLOY,
    swatch: 'linear-gradient(135deg,#b07a4a,#5f3a1e)',
  },
};

/** Preset used when a member has no material, or one this build doesn't know. */
export const FALLBACK_FINISH = 'aluminumStd';

/**
 * Part classes whose colours the finish preset owns: the aluminium profiles
 * themselves. `M-UNKNOWN` counts because unclassified geometry in a profile
 * drawing is still the profile, and so does a part with no class at all (a
 * plain DXF import).
 *
 * Everything else keeps the colours the CAD side classified it with — glass
 * stays glassy, EPDM gaskets stay black, the nylon thermal break stays ivory and
 * hardware stays steel-coloured. Turning those grey too would make a whole
 * window look like one lump of metal.
 */
const FINISH_CLASSES = /^M-(ALU|BEAD|UNKNOWN)$/;

/** Does the member's finish preset own the colours of this shape? */
export function takesFinish(style) {
  const code = style?.classCode;
  if (!code) return true;
  return FINISH_CLASSES.test(code);
}

/**
 * Resolve the colours and material parameters for one shape of one member.
 *
 * `style` is the imported per-shape record from `asset.js`
 * (`{ classCode, layer, label, face, section, material }`) or `undefined`.
 * Returns `{ face, section, faceDef, sectionDef, presetOwns }` where the colours
 * are whatever `THREE.Color` accepts and the two `*Def`s carry
 * `{ metalness, roughness }` for that surface kind.
 *
 * A shape with neither colour ends up with both `null`, which means "leave this
 * one to the member's plain single-colour material".
 */
export function resolveShapeColors(finishKey, style) {
  const f = MATERIALS[finishKey] ?? MATERIALS[FALLBACK_FINISH];
  const presetOwns = takesFinish(style);

  const wall = presetOwns ? f.color : style?.face ?? null;
  // An imported part that only carries one of the two colours is single-toned:
  // mirror it onto the other surface rather than handing three.js a null colour
  // (which it would silently turn into white).
  const cap = presetOwns ? f.sectionColor ?? f.color : style?.section ?? null;

  return {
    face: wall ?? cap,
    section: cap ?? wall,
    presetOwns,
    faceDef: { metalness: f.metalness, roughness: f.roughness },
    sectionDef: {
      metalness: f.sectionMetalness ?? f.metalness,
      roughness: f.sectionRoughness ?? f.roughness,
    },
  };
}
