import { profiles, flatten, buildGrid, evalGrid, packIndexed, refUnsigned, segStart, segEnd, rng, windingExact } from './profile.mjs';
const TAU = Math.PI * 2;
import { writeFileSync } from 'node:fs';
const out = [];
for (const [name, make] of Object.entries(profiles)) {
  const segs = flatten(make());
  if (windingExact(segs, 0.001, 0.002) === 0 && name.match(/flower|stamp|spikes/)) throw new Error('bad orientation ' + name);
  for (const res of [64, 128]) {
    const g = buildGrid(segs, { res, sub: 2, cap: 1e9 }), ix = packIndexed(g);
    const size = Math.max(g.bb[2] - g.bb[0], g.bb[3] - g.bb[1]);
    const rnd = rng(777); let signBad = 0, maxErr = 0, n = 0, nearN = 0, cand = 0;
    for (let i = 0; i < 200000; i++) {
      let px, py;
      if (i % 2) { const s = segs[Math.floor(rnd() * segs.length)], a = (i % 4 === 1) ? segEnd(s) : segStart(s), b = segEnd(s), t = (i % 4 === 1) ? 0 : rnd(), m = (rnd() - 0.5) * (i % 8 < 4 ? 2e-3 : 0.2) * size; px = a[0] + (b[0] - a[0]) * t + m * (rnd() - 0.5); py = a[1] + (b[1] - a[1]) * t + m * (rnd() - 0.5); }
      else { px = g.gx0 + rnd() * g.nx * g.cell; py = g.gy0 + rnd() * g.ny * g.cell; }
      const fx = Math.fround(px), fy = Math.fround(py);
      let d = Infinity; for (const s of segs) d = Math.min(d, refUnsigned(s, fx, fy));
      const ref = windingExact(segs, fx, fy) !== 0 ? -d : d;
      const c = { n: 0 }, v = evalGrid(g, fx, fy, c); n++; cand += c.n;
      maxErr = Math.max(maxErr, Math.abs(Math.abs(v) - d));
      if (d > 4e-7 * size) { nearN++; if (Math.sign(v) !== Math.sign(ref)) signBad++; }
    }
    let extBad = 0, extMaxRatio = 0, jump = 0;
    for (let i = 0; i < 20000; i++) {
      const ang = rnd() * TAU, rad = size * (0.8 + rnd() * 3), px = (g.bb[0] + g.bb[2]) / 2 + rad * Math.cos(ang), py = (g.bb[1] + g.bb[3]) / 2 + rad * Math.sin(ang);
      const x1 = g.gx0 + g.nx * g.cell, y1 = g.gy0 + g.ny * g.cell, e = 1e-6 * size;
      const qx = Math.min(Math.max(px, g.gx0 + e), x1 - e), qy = Math.min(Math.max(py, g.gy0 + e), y1 - e);
      if (qx === px && qy === py) continue;
      const dq = evalGrid(g, qx, qy), bound = Math.hypot(px - qx, py - qy, dq);
      let d = Infinity; for (const s of segs) d = Math.min(d, refUnsigned(s, px, py));
      if (bound > d * (1 + 1e-6)) extBad++;
      extMaxRatio = Math.max(extMaxRatio, d / bound);
    }
    const row = { profile: name, segs: segs.length, res, cells: g.stats.cells, meanList: +g.stats.mean.toFixed(2), maxList: g.stats.maxLen, flatMB: +(g.stats.bytes / 1048576).toFixed(2), indexedMB: +(ix.bytes / 1048576).toFixed(2), meanCandPerQuery: +(cand / n).toFixed(2), maxAbsErrRel: +(maxErr / size).toExponential(2), signChecked: nearN, signMismatch: signBad, exteriorBoundViolations: extBad, exteriorWorstTrueOverBound: +extMaxRatio.toFixed(4) };
    out.push(row); console.log(JSON.stringify(row));
  }
}
writeFileSync(new URL('./exp4_results.json', import.meta.url), JSON.stringify(out, null, 1));
