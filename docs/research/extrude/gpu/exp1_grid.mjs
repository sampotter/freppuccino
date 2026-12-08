import { profiles, flatten, buildGrid, evalGrid, evalBrutePacked, refSigned, rng } from './profile.mjs';
import { writeFileSync } from 'node:fs';

const results = [];
for (const [name, make] of Object.entries(profiles)) {
  const segs = flatten(make());
  const arcs = segs.filter(s => s.t === 'A').length;
  for (const res of [32, 64, 128, 256]) {
    const t0 = performance.now();
    const g = buildGrid(segs, { res, sub: 2, cap: 24 });
    const build = performance.now() - t0;
    const rnd = rng(12345), N = 40000;
    const [x0, y0, x1, y1] = g.bb, size = Math.max(x1 - x0, y1 - y0);
    let maxErr = 0, signBad = 0, exactN = 0, farN = 0, farViol = 0, bandMaxErr = 0, flagSignBad = 0;
    const counter = { n: 0 };
    let bandCount = 0, bandCand = 0;
    for (let i = 0; i < N; i++) {
      const px = g.gx0 + rnd() * g.nx * g.cell, py = g.gy0 + rnd() * g.ny * g.cell;
      const ref = refSigned(segs, px, py);
      const c = { n: 0 };
      const v = evalGrid(g, px, py, c);
      counter.n += c.n;
      if (Math.abs(ref) < 0.05 * size) { bandCount++; bandCand += c.n; }
      if (c.n === 0) {
        farN++;
        if (Math.abs(v) > Math.abs(ref) + 1e-6 * size || (Math.sign(v) !== Math.sign(ref))) farViol++;
      } else {
        exactN++;
        const e = Math.abs(Math.abs(v) - Math.abs(ref));
        maxErr = Math.max(maxErr, e);
        if (Math.abs(ref) < 0.05 * size) bandMaxErr = Math.max(bandMaxErr, e);
        if (Math.abs(ref) > 2e-6 * size && Math.sign(v) !== Math.sign(ref)) signBad++;
      }
      if (i < 4000) {
        const b = evalBrutePacked(g, px, py);
        if (Math.abs(ref) > 2e-6 * size && Math.sign(b) !== Math.sign(ref)) flagSignBad++;
      }
    }
    const row = {
      profile: name, segs: segs.length, arcs, res, cells: g.stats.cells, buildMs: +build.toFixed(1),
      meanList: +g.stats.mean.toFixed(2), maxList: g.stats.maxLen, farCells: g.stats.far,
      meanCandPerSample: +(counter.n / exactN).toFixed(2), meanCandNearSurface: +(bandCand / bandCount).toFixed(2),
      kB: +(g.stats.bytes / 1024).toFixed(1), tex: `${g.texW}x${g.texH}`,
      maxAbsErrRel: +(maxErr / size).toExponential(2), signMismatch: signBad, bruteFlagSignMismatch: flagSignBad,
      farSamples: farN, farBoundViolations: farViol,
    };
    results.push(row);
    console.log(JSON.stringify(row));
  }
}
writeFileSync(new URL('./exp1_results.json', import.meta.url), JSON.stringify(results, null, 1));
