import { curves, fits } from '../gpu/perf/curves.mjs';
import { profiles, segStart, segEnd } from '../gpu/profile.mjs';
import { writeFileSync } from 'fs';
const toArcs = loop => {
  const out = [];
  for (const s of loop) {
    if (s.t === 'L') { out.push([s.ax, s.ay, s.bx, s.by, 0]); continue; }
    const n = Math.max(1, Math.ceil(Math.abs(s.sweep) / (0.9 * Math.PI)));
    for (let i = 0; i < n; i++) {
      const a0 = s.a0 + s.sweep * i / n, a1 = s.a0 + s.sweep * (i + 1) / n;
      out.push([s.cx + s.r * Math.cos(a0), s.cy + s.r * Math.sin(a0), s.cx + s.r * Math.cos(a1), s.cy + s.r * Math.sin(a1), Math.tan(s.sweep / n / 4)]);
    }
  }
  for (let i = 0; i < out.length; i++) { const nx = out[(i + 1) % out.length]; out[i][2] = nx[0]; out[i][3] = nx[1]; }
  return out;
};
const fx = {};
for (const name of ['blob12', 'blob40', 'ring60']) for (const tol of [1e-4, 1e-5]) {
  const loops = curves[name]();
  fx[`${name}_chords_${tol}`] = fits.shipped(loops, 2 * tol).map(toArcs);
  fx[`${name}_biarc_${tol}`] = fits.biarcBisect(loops, 2 * tol).map(toArcs);
}
for (const [k, f] of Object.entries(profiles)) fx[k] = f().map(toArcs);
const poly = (n, R, cx = 0, cy = 0, star = 0, ccw = true) => { const p = []; for (let i = 0; i < n; i++) { const a = (ccw ? i : -i) / n * 2 * Math.PI, r = R * (i % 2 && star ? 1 - star : 1); p.push([cx + r * Math.cos(a), cy + r * Math.sin(a)]); } return p.map((q, i) => [q[0], q[1], p[(i + 1) % n][0], p[(i + 1) % n][1], 0]); };
const rect = (x0, y0, x1, y1) => [[x0, y0, x1, y0, 0], [x1, y0, x1, y1, 0], [x1, y1, x0, y1, 0], [x0, y1, x0, y0, 0]];
fx.spike = [[[0, 0, 1, 0, 0], [1, 0, 0.5, 1e-3, 0], [0.5, 1e-3, 0.5, 1, 0], [0.5, 1, 0, 0, 0]]];
fx.notch = [[[0, 0, 1, 0, 0], [1, 0, 1, 1, 0], [1, 1, 0.501, 1, 0], [0.501, 1, 0.5, 0.2, 0], [0.5, 0.2, 0.499, 1, 0], [0.499, 1, 0, 1, 0], [0, 1, 0, 0, 0]]];
fx.tinyholes = [rect(0, 0, 1, 1), ...[0.2, 0.5, 0.8].map(c => rect(c, c + 1e-4, c + 1e-4, c).map(s => s))];
fx.aspect2000 = [rect(0, 0, 2000, 1)];
fx.gon2000 = [poly(2000, 1)];
fx.touching = [rect(0, 0, 1, 1), rect(1, 0, 2, 1)];
fx.blob40_far = curves.blob40().length && fits.shipped(curves.blob40(), 2e-5).map(toArcs).map(l => l.map(s => [s[0] + 1000, s[1] - 700, s[2] + 1000, s[3] - 700, s[4]]));
fx.blob12_tiny = fits.biarcBisect(curves.blob12(), 2e-5).map(toArcs).map(l => l.map(s => [s[0] * 1e-4, s[1] * 1e-4, s[2] * 1e-4, s[3] * 1e-4, s[4]]));
writeFileSync('fixtures.json', JSON.stringify(fx));
for (const [k, v] of Object.entries(fx)) console.log(k, v.reduce((a, l) => a + l.length, 0));
