import { profiles, flatten, buildGrid, evalGrid, rng } from './profile.mjs';
import { writeFileSync } from 'node:fs';
const out = [];
for (const name of ['gear24', 'gear120', 'islands', 'star400', 'blob64']) {
  const segs = flatten(profiles[name]()), g = buildGrid(segs, { res: 128, sub: 2, cap: 1e9 });
  const w = g.nx * g.cell, h = g.ny * g.cell, size = Math.max(g.bb[2] - g.bb[0], g.bb[3] - g.bb[1]);
  for (const B of [256, 512, 1024, 2048]) {
    const tex = new Float32Array(B * B);
    for (let j = 0; j < B; j++) for (let i = 0; i < B; i++) tex[i + j * B] = evalGrid(g, g.gx0 + (i + 0.5) / B * w, g.gy0 + (j + 0.5) / B * h);
    const samp = (x, y) => {
      const u = (x - g.gx0) / w * B - 0.5, v = (y - g.gy0) / h * B - 0.5;
      const i = Math.max(0, Math.min(B - 2, Math.floor(u))), j = Math.max(0, Math.min(B - 2, Math.floor(v))), fu = u - i, fv = v - j;
      return (tex[i + j * B] * (1 - fu) + tex[i + 1 + j * B] * fu) * (1 - fv) + (tex[i + (j + 1) * B] * (1 - fu) + tex[i + 1 + (j + 1) * B] * fu) * fv;
    };
    const rnd = rng(99); let maxErr = 0, maxOver = 0, signFlip = 0, n = 0, surfShift = 0;
    for (let k = 0; k < 400000; k++) {
      const x = g.gx0 + (0.02 + 0.96 * rnd()) * w, y = g.gy0 + (0.02 + 0.96 * rnd()) * h;
      const e = evalGrid(g, x, y); if (Math.abs(e) > 0.02 * size) continue;
      const b = samp(x, y); n++;
      maxErr = Math.max(maxErr, Math.abs(b - e)); maxOver = Math.max(maxOver, Math.abs(b) - Math.abs(e));
      if (Math.sign(b) !== Math.sign(e)) { signFlip++; surfShift = Math.max(surfShift, Math.abs(e)); }
    }
    const row = { profile: name, segs: segs.length, baked: B, MB: +(B * B * 4 / 1048576).toFixed(1), texelRel: +(w / B / size).toExponential(2), maxErrRel: +(maxErr / size).toExponential(2), maxOverestimateRel: +(maxOver / size).toExponential(2), surfaceShiftRel: +(surfShift / size).toExponential(2), samples: n };
    out.push(row); console.log(JSON.stringify(row));
  }
}
writeFileSync(new URL('./exp3_results.json', import.meta.url), JSON.stringify(out, null, 1));
