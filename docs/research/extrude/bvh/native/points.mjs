import { rng } from '../../gpu/profile.mjs';
import { writeFileSync } from 'fs';
const TAU = Math.PI * 2;
function pts(n, R, rough, seed, cx = 0, cy = 0, ccw = true) {
  const rnd = rng(seed), P = [];
  for (let i = 0; i < n; i++) {
    const a = (ccw ? i : n - i) / n * TAU, r = R * (1 - rough + 2 * rough * rnd());
    P.push([cx + r * Math.cos(a), cy + r * Math.sin(a)]);
  }
  return P;
}
writeFileSync('profiles.json', JSON.stringify({
  blob12: [pts(12, 1, 0.22, 5)],
  blob40: [pts(40, 1, 0.12, 9)],
  ring60: [pts(60, 1, 0.06, 21), pts(24, 0.55, 0.1, 33, 0.03, -0.02, false)],
}));
