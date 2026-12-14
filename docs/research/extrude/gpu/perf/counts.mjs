import { flatten, buildGrid, bbox } from '../profile.mjs';
import { curves, fits, deviation, buildBvh, packScene } from './curves.mjs';
import { writeFileSync } from 'node:fs';

const rows = [];
for (const [name, make] of Object.entries(curves)) {
  const loops = make();
  for (const rel of [1e-4, 1e-5, 1e-6]) {
    const tol = rel * 2;
    for (const [fit, fn] of Object.entries(fits)) {
      const t0 = performance.now();
      const fitted = fn(loops, tol);
      const fitMs = performance.now() - t0;
      const segs = flatten(fitted);
      const res = Math.min(128, Math.max(32, Math.round(8 * Math.sqrt(segs.length))));
      const t1 = performance.now();
      const g = buildGrid(segs, { res, sub: 2, cap: 1e9 });
      const gridMs = performance.now() - t1;
      const s = packScene(segs, g, buildBvh(segs));
      const row = {
        curve: name, spans: loops.reduce((a, l) => a + l.length, 0), tolRel: rel, fit, segments: segs.length,
        arcs: segs.filter(x => x.t === 'A').length, maxDevOverTol: +(deviation(loops, fitted) / tol).toFixed(3),
        gridRes: res, meanList: +s.meanList.toFixed(2), maxList: s.maxList, kB: +(s.texels * 16 / 1024).toFixed(0),
        fitMs: +fitMs.toFixed(1), gridMs: +gridMs.toFixed(0),
      };
      rows.push(row);
      console.log(JSON.stringify(row));
    }
  }
}
writeFileSync(new URL('./counts_results.json', import.meta.url), JSON.stringify(rows, null, 1));
