import assert from 'node:assert/strict';
import { MATERIALS, BARE_ALLOY, FALLBACK_FINISH, takesFinish, resolveShapeColors } from '../src/finish.js';
import { DEFAULT_MATERIAL } from '../src/members.js';

let passed = 0;
const test = (name, fn) => {
  try {
    fn();
    passed++;
    console.log('  ok  ', name);
  } catch (e) {
    console.log('  FAIL', name, '\n       ', e.message);
    process.exitCode = 1;
  }
};

/** Rough sRGB luminance (0..1) of a 0xRRGGBB number, for "is it silver-white". */
const lum = (hex) => {
  const r = (hex >> 16) & 0xff;
  const g = (hex >> 8) & 0xff;
  const b = hex & 0xff;
  return (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255;
};

/** The colour the CAD side records for its M-ALU class. */
const aluStyle = { classCode: 'M-ALU', face: '#B8BEC6', section: '#8C949E' };

console.log('finish presets');

test('every preset is complete and self-consistent', () => {
  for (const [k, m] of Object.entries(MATERIALS)) {
    assert.ok(m.label, `${k} has no label`);
    assert.equal(typeof m.color, 'number', `${k}.color must be a 0xRRGGBB number`);
    assert.equal(typeof m.metalness, 'number', `${k}.metalness`);
    assert.equal(typeof m.roughness, 'number', `${k}.roughness`);
    assert.ok(m.metalness >= 0 && m.metalness <= 1, `${k}.metalness out of range`);
    assert.ok(m.roughness >= 0 && m.roughness <= 1, `${k}.roughness out of range`);
    assert.ok(m.swatch, `${k} has no CSS swatch`);
    if (m.sectionColor !== undefined) {
      assert.equal(typeof m.sectionColor, 'number', `${k}.sectionColor`);
      assert.ok(m.sectionMetalness >= 0 && m.sectionMetalness <= 1, `${k}.sectionMetalness`);
      assert.ok(m.sectionRoughness >= 0 && m.sectionRoughness <= 1, `${k}.sectionRoughness`);
    }
  }
});

test('the default finish exists and is not a single-tone grey', () => {
  assert.ok(MATERIALS[DEFAULT_MATERIAL], `DEFAULT_MATERIAL "${DEFAULT_MATERIAL}" is not a preset`);
  assert.ok(MATERIALS[FALLBACK_FINISH], `FALLBACK_FINISH "${FALLBACK_FINISH}" is not a preset`);
  const m = MATERIALS[DEFAULT_MATERIAL];
  assert.notEqual(m.sectionColor, m.color, 'default preset must have a distinct cross-section colour');
});

test('铝合金常规: face is the colour sampled off the photo, section is bare alloy', () => {
  const m = MATERIALS.aluminumStd;
  assert.equal(m.label, '铝常规');
  assert.equal(m.color, 0x75757f, 'face must be the sampled #75757f');
  assert.equal(m.sectionColor, 0xe9ecef, 'section must be bare-alloy #e9ecef');
  // Coated outside (a dielectric, matte) vs milled end (metal, shinier).
  assert.ok(m.metalness < 0.2, 'a powder-coated face is not metallic');
  assert.ok(m.sectionMetalness > 0.6, 'a sawn aluminium end is metallic');
  assert.ok(m.sectionRoughness < m.roughness, 'the sawn end is smoother than the coating');
});

test('every preset shows a silver-white cross-section', () => {
  for (const [k, m] of Object.entries(MATERIALS)) {
    if (m.sectionColor === undefined) continue;
    assert.ok(lum(m.sectionColor) > 0.75, `${k} cross-section ${m.sectionColor.toString(16)} is not silver-white`);
  }
  assert.equal(BARE_ALLOY.sectionColor, 0xe9ecef);
});

test('no shipped preset is accidentally single-tone', () => {
  const mono = Object.entries(MATERIALS)
    .filter(([, m]) => m.sectionColor === undefined)
    .map(([k]) => k);
  assert.deepEqual(mono, [], 'all presets carry a cross-section colour');
});

console.log('which parts a finish owns');

test('aluminium profiles are owned by the finish preset', () => {
  for (const code of ['M-ALU', 'M-BEAD', 'M-UNKNOWN']) {
    assert.equal(takesFinish({ classCode: code }), true, code);
  }
  assert.equal(takesFinish(undefined), true, 'a plain DXF import is a profile');
  assert.equal(takesFinish({}), true, 'a part with no class code is a profile');
});

test('glass, gaskets, thermal breaks, wool and hardware keep their own colours', () => {
  for (const code of ['M-GLASS', 'M-GASKET', 'M-BRUSH', 'M-PA', 'M-WOOL', 'M-HW', 'M-STEEL']) {
    assert.equal(takesFinish({ classCode: code }), false, code);
  }
});

console.log('colour resolution');

test('the preset beats the asset colours on a profile (the reported bug)', () => {
  const r = resolveShapeColors('aluminumStd', aluStyle);
  assert.equal(r.face, 0x75757f, 'elevation face must be the preset colour, not the asset #B8BEC6');
  assert.equal(r.section, 0xe9ecef, 'cross-section must be the preset colour, not the asset #8C949E');
  assert.equal(r.presetOwns, true);
  assert.deepEqual(r.faceDef, { metalness: 0.08, roughness: 0.55 });
  assert.deepEqual(r.sectionDef, { metalness: 0.85, roughness: 0.32 });
});

test('switching preset actually changes the colour', () => {
  const a = resolveShapeColors('aluminumStd', aluStyle);
  const b = resolveShapeColors('graphite', aluStyle);
  assert.notEqual(a.face, b.face, 'presets must not render identically');
  assert.equal(b.face, MATERIALS.graphite.color);
  assert.equal(b.section, MATERIALS.graphite.sectionColor);
});

test('a non-profile part keeps the CAD colours and ignores the preset', () => {
  const glass = { classCode: 'M-GLASS', face: '#CFE0E6', section: '#CFE0E6' };
  const r = resolveShapeColors('aluminumStd', glass);
  assert.equal(r.face, '#CFE0E6');
  assert.equal(r.section, '#CFE0E6');
  assert.equal(r.presetOwns, false);
});

test('a single-toned imported part stays single-toned (never renders black)', () => {
  // Only a section colour given: the elevation face must fall back to it, not
  // to null (three.js turns a null colour into white).
  const r = resolveShapeColors('aluminumStd', { classCode: 'M-GLASS', section: '#CFE0E6' });
  assert.equal(r.face, '#CFE0E6');
  assert.equal(r.section, '#CFE0E6');
  const r2 = resolveShapeColors('aluminumStd', { classCode: 'M-GLASS', face: '#CFE0E6' });
  assert.equal(r2.face, '#CFE0E6');
  assert.equal(r2.section, '#CFE0E6');
});

test('a DXF import with no styles at all still gets the two-tone', () => {
  const r = resolveShapeColors('aluminumStd', undefined);
  assert.equal(r.face, 0x75757f);
  assert.equal(r.section, 0xe9ecef);
});

test('an unknown material falls back to the default preset', () => {
  const r = resolveShapeColors('no-such-finish', aluStyle);
  const d = MATERIALS[FALLBACK_FINISH];
  assert.equal(r.face, d.color);
  assert.equal(r.section, d.sectionColor);
});

test('a preset without a section colour paints both surfaces the same', () => {
  // Guard for future presets: no sectionColor -> single colour, still no null.
  MATERIALS.__probe = { label: 'probe', color: 0x123456, metalness: 0.2, roughness: 0.4, swatch: 'none' };
  try {
    const r = resolveShapeColors('__probe', aluStyle);
    assert.equal(r.face, 0x123456);
    assert.equal(r.section, 0x123456);
    assert.deepEqual(r.sectionDef, { metalness: 0.2, roughness: 0.4 });
  } finally {
    delete MATERIALS.__probe;
  }
});

console.log(`\nfinish: ${passed} passed`);
