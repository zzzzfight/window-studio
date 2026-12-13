import fs from 'node:fs';
import Drawing from 'dxf-writer';

const d = new Drawing();
d.setUnits('Millimeters');
d.addLayer('PROFILE', Drawing.ACI.CYAN, 'CONTINUOUS');
d.setActiveLayer('PROFILE');

// 85 series door-sill section (mm): stepped base with a raised platform.
const outer = [
  [0, 0], [85, 0], [85, 18], [78, 18], [78, 22], [70, 22], [70, 18],
  [15, 18], [15, 22], [7, 22], [7, 18], [0, 18],
];
// three hollow chambers (walls ~3 mm)
const chambers = [
  [[3, 3], [30, 3], [30, 15], [3, 15]],
  [[33, 3], [55, 3], [55, 15], [33, 15]],
  [[58, 3], [82, 3], [82, 15], [58, 15]],
];

d.drawPolyline(outer, true);
for (const c of chambers) d.drawPolyline(c, true);

fs.writeFileSync('samples/demo-85.dxf', d.toDxfString());
console.log('wrote samples/demo-85.dxf');
