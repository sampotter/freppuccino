const TAU = Math.PI * 2;
const cross = (ax, ay, bx, by) => ax * by - ay * bx;

export function line(ax, ay, bx, by) { return { t: 'L', ax, ay, bx, by }; }
export function arc(cx, cy, r, a0, sweep) { return { t: 'A', cx, cy, r, a0, sweep }; }

export function segStart(s) { return s.t === 'L' ? [s.ax, s.ay] : [s.cx + s.r * Math.cos(s.a0), s.cy + s.r * Math.sin(s.a0)]; }
export function segEnd(s) { return s.t === 'L' ? [s.bx, s.by] : [s.cx + s.r * Math.cos(s.a0 + s.sweep), s.cy + s.r * Math.sin(s.a0 + s.sweep)]; }
function tanStart(s) {
  if (s.t === 'L') { const dx = s.bx - s.ax, dy = s.by - s.ay, l = Math.hypot(dx, dy); return [dx / l, dy / l]; }
  const g = Math.sign(s.sweep); return [-Math.sin(s.a0) * g, Math.cos(s.a0) * g];
}
function tanEnd(s) {
  if (s.t === 'L') return tanStart(s);
  const g = Math.sign(s.sweep), a = s.a0 + s.sweep; return [-Math.sin(a) * g, Math.cos(a) * g];
}

export function arcFromTangent(p0, t0, p1) {
  const vx = p1[0] - p0[0], vy = p1[1] - p0[1];
  const nx = -t0[1], ny = t0[0];
  const nv = nx * vx + ny * vy, vv = vx * vx + vy * vy;
  if (Math.abs(nv) < 1e-12 * vv) return line(p0[0], p0[1], p1[0], p1[1]);
  const k = vv / (2 * nv);
  const cx = p0[0] + nx * k, cy = p0[1] + ny * k, r = Math.abs(k);
  const a0 = Math.atan2(p0[1] - cy, p0[0] - cx), a1 = Math.atan2(p1[1] - cy, p1[0] - cx);
  let sweep = a1 - a0;
  if (k > 0) { while (sweep <= 0) sweep += TAU; } else { while (sweep >= 0) sweep -= TAU; }
  return arc(cx, cy, r, a0, sweep);
}

export function biarc(p0, t0, p1, t1) {
  const vx = p1[0] - p0[0], vy = p1[1] - p0[1];
  const tx = t0[0] + t1[0], ty = t0[1] + t1[1];
  const vt = vx * tx + vy * ty, vv = vx * vx + vy * vy;
  const den = 2 * (1 - (t0[0] * t1[0] + t0[1] * t1[1]));
  let d;
  if (Math.abs(den) < 1e-12) d = vv / (4 * (vx * t1[0] + vy * t1[1]));
  else d = (-vt + Math.sqrt(vt * vt + den * vv)) / den;
  const pm = [(p0[0] + d * t0[0] + p1[0] - d * t1[0]) / 2, (p0[1] + d * t0[1] + p1[1] - d * t1[1]) / 2];
  const a = arcFromTangent(p0, t0, pm);
  const b = reverse(arcFromTangent(p1, [-t1[0], -t1[1]], pm));
  return [a, b];
}

export function reverse(s) {
  if (s.t === 'L') return line(s.bx, s.by, s.ax, s.ay);
  return arc(s.cx, s.cy, s.r, s.a0 + s.sweep, -s.sweep);
}

export function circle(cx, cy, r, ccw = true) {
  return ccw ? [arc(cx, cy, r, 0, Math.PI), arc(cx, cy, r, Math.PI, Math.PI)]
             : [arc(cx, cy, r, 0, -Math.PI), arc(cx, cy, r, -Math.PI, -Math.PI)];
}

export function gear(teeth, rRoot, rTip, cx = 0, cy = 0) {
  const segs = [], step = TAU / teeth;
  for (let i = 0; i < teeth; i++) {
    const a = i * step;
    const t0 = a, t1 = a + step * 0.2, r0 = a + step * 0.5, r1 = a + step * 0.7;
    const P = (r, ang) => [cx + r * Math.cos(ang), cy + r * Math.sin(ang)];
    segs.push(arc(cx, cy, rTip, t0, t1 - t0));
    const p1 = P(rTip, t1), p2 = P(rRoot, r0);
    segs.push(line(p1[0], p1[1], p2[0], p2[1]));
    segs.push(arc(cx, cy, rRoot, r0, r1 - r0));
    const p3 = P(rRoot, r1), p4 = P(rTip, a + step);
    segs.push(line(p3[0], p3[1], p4[0], p4[1]));
  }
  return segs;
}

function rng(seed) { let s = seed >>> 0; return () => { s = (s + 0x6D2B79F5) | 0; let t = Math.imul(s ^ (s >>> 15), 1 | s); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296; }; }
export { rng };

export function blob(samples, R, harmonics, seed, cx = 0, cy = 0, ccw = true) {
  const rnd = rng(seed), hs = [];
  for (let k = 2; k < 2 + harmonics; k++) hs.push([k, (0.35 / k) * (0.5 + rnd()), rnd() * TAU]);
  const f = th => { let r = 1, dr = 0; for (const [k, a, ph] of hs) { r += a * Math.cos(k * th + ph); dr -= a * k * Math.sin(k * th + ph); } return [R * r, R * dr]; };
  const pts = [], tans = [];
  for (let i = 0; i < samples; i++) {
    const th = (i / samples) * TAU, [r, dr] = f(th);
    pts.push([cx + r * Math.cos(th), cy + r * Math.sin(th)]);
    const tx = dr * Math.cos(th) - r * Math.sin(th), ty = dr * Math.sin(th) + r * Math.cos(th), l = Math.hypot(tx, ty);
    tans.push([tx / l, ty / l]);
  }
  let segs = [];
  for (let i = 0; i < samples; i++) { const j = (i + 1) % samples; segs.push(...biarc(pts[i], tans[i], pts[j], tans[j])); }
  if (!ccw) segs = segs.reverse().map(reverse);
  return segs;
}

export function polygon(n, R, cx = 0, cy = 0, star = 0) {
  const segs = [], P = i => { const a = (i / n) * TAU, r = R * (1 - (i % 2 ? star : 0)); return [cx + r * Math.cos(a), cy + r * Math.sin(a)]; };
  for (let i = 0; i < n; i++) { const a = P(i), b = P((i + 1) % n); segs.push(line(a[0], a[1], b[0], b[1])); }
  return segs;
}

export function flower(n, R, rho) {
  const segs = [], P = i => { const a = TAU * (i + 0.5) / n, x = R * Math.cos(Math.PI / n) + Math.sqrt(rho * rho - (R * Math.sin(Math.PI / n)) ** 2); return [x * Math.cos(a), x * Math.sin(a)]; };
  for (let i = 0; i < n; i++) {
    const cx = R * Math.cos(TAU * i / n), cy = R * Math.sin(TAU * i / n), p0 = P(i - 1), p1 = P(i);
    const a0 = Math.atan2(p0[1] - cy, p0[0] - cx); let sw = Math.atan2(p1[1] - cy, p1[0] - cx) - a0; while (sw <= 0) sw += TAU;
    segs.push(arc(cx, cy, rho, a0, sw));
  }
  return segs;
}
export function stamp(n, R0, rho) {
  const segs = [], al = 2 * Math.asin(rho / (2 * R0)), P = a => [R0 * Math.cos(a), R0 * Math.sin(a)];
  for (let i = 0; i < n; i++) {
    const ph = TAU * i / n, nx = TAU * (i + 1) / n, c = P(ph), p0 = P(ph - al), p1 = P(ph + al);
    const a0 = Math.atan2(p0[1] - c[1], p0[0] - c[0]); let sw = Math.atan2(p1[1] - c[1], p1[0] - c[0]) - a0; while (sw >= 0) sw -= TAU;
    segs.push(arc(c[0], c[1], rho, a0, sw));
    segs.push(arc(0, 0, R0, ph + al, nx - al - (ph + al)));
  }
  return segs;
}

export const profiles = {
  flower12() { return [flower(12, 0.7, 0.3)]; },
  flower90() { return [flower(90, 0.9, 0.1)]; },
  stamp16() { return [stamp(16, 1, 0.12)]; },
  stamp7deep() { return [stamp(7, 1, 0.42)]; },
  spikes() { return [polygon(60, 1, 0, 0, 0.9)]; },
  gear24() { return [gear(24, 0.8, 1.0), circle(0, 0, 0.25, false), ...[0, 1, 2, 3, 4, 5].map(i => circle(0.52 * Math.cos(i * TAU / 6), 0.52 * Math.sin(i * TAU / 6), 0.1, false))]; },
  gear120() { return [gear(120, 0.93, 1.0), circle(0, 0, 0.3, false)]; },
  blob64() { return [blob(32, 1, 6, 7), blob(16, 0.3, 3, 11, 0.1, 0.05, false)]; },
  blob1k() { return [blob(500, 1, 24, 3)]; },
  islands() {
    const loops = [];
    for (let j = 0; j < 8; j++) for (let i = 0; i < 8; i++) {
      const cx = (i - 3.5) * 0.25, cy = (j - 3.5) * 0.25, k = (i + j * 8) % 3;
      if (k === 0) { loops.push(blob(10, 0.09, 4, 100 + i + j * 8, cx, cy)); loops.push(circle(cx, cy, 0.03, false)); }
      else if (k === 1) loops.push(gear(8, 0.07, 0.1, cx, cy));
      else loops.push(polygon(10, 0.1, cx, cy, 0.5));
    }
    return loops;
  },
  polyCircle1k() { return [polygon(1000, 1)]; },
  star400() { return [polygon(400, 1, 0, 0, 0.3)]; },
};

export function flatten(loops) {
  const segs = [];
  for (const loop of loops) {
    const n = loop.length;
    for (let i = 0; i < n; i++) {
      const s = { ...loop[i] }, prev = loop[(i + n - 1) % n], next = loop[(i + 1) % n];
      s.fs = cornerFlag(tanEnd(prev), tanStart(s));
      s.fe = cornerFlag(tanEnd(s), tanStart(next));
      segs.push(s);
    }
  }
  return segs;
}
function cornerFlag(t0, t1) {
  const c = cross(t0[0], t0[1], t1[0], t1[1]), d = t0[0] * t1[0] + t0[1] * t1[1];
  if (d > 0.5 || c === 0) return 0;
  return c > 0 ? 1 : -1;
}

export function bbox(segs) {
  let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
  const add = (x, y) => { x0 = Math.min(x0, x); y0 = Math.min(y0, y); x1 = Math.max(x1, x); y1 = Math.max(y1, y); };
  for (const s of segs) {
    const a = segStart(s), b = segEnd(s); add(a[0], a[1]); add(b[0], b[1]);
    if (s.t === 'A') for (let k = -8; k <= 8; k++) {
      const ang = k * Math.PI / 2, lo = Math.min(s.a0, s.a0 + s.sweep), hi = Math.max(s.a0, s.a0 + s.sweep);
      if (ang >= lo && ang <= hi) add(s.cx + s.r * Math.cos(ang), s.cy + s.r * Math.sin(ang));
    }
  }
  return [x0, y0, x1, y1];
}

export function refUnsigned(s, px, py) {
  if (s.t === 'L') {
    const bax = s.bx - s.ax, bay = s.by - s.ay, pax = px - s.ax, pay = py - s.ay;
    const h = Math.min(1, Math.max(0, (pax * bax + pay * bay) / (bax * bax + bay * bay)));
    return Math.hypot(pax - bax * h, pay - bay * h);
  }
  const qx = px - s.cx, qy = py - s.cy;
  let rel = Math.atan2(qy, qx) - s.a0;
  if (s.sweep > 0) { rel = ((rel % TAU) + TAU) % TAU; if (rel <= s.sweep) return Math.abs(Math.hypot(qx, qy) - s.r); }
  else { rel = ((-rel % TAU) + TAU) % TAU; if (rel <= -s.sweep) return Math.abs(Math.hypot(qx, qy) - s.r); }
  const a = segStart(s), b = segEnd(s);
  return Math.min(Math.hypot(px - a[0], py - a[1]), Math.hypot(px - b[0], py - b[1]));
}

export function refWinding(segs, px, py) {
  let w = 0;
  const ang = (ax, ay, bx, by) => Math.atan2(cross(ax - px, ay - py, bx - px, by - py), (ax - px) * (bx - px) + (ay - py) * (by - py));
  for (const s of segs) {
    if (s.t === 'L') w += ang(s.ax, s.ay, s.bx, s.by);
    else {
      const n = Math.max(8, Math.ceil(Math.abs(s.sweep) * 64));
      let x = s.cx + s.r * Math.cos(s.a0), y = s.cy + s.r * Math.sin(s.a0);
      for (let i = 1; i <= n; i++) { const a = s.a0 + s.sweep * i / n, nx = s.cx + s.r * Math.cos(a), ny = s.cy + s.r * Math.sin(a); w += ang(x, y, nx, ny); x = nx; y = ny; }
    }
  }
  return Math.round(w / TAU);
}

export function refSigned(segs, px, py) {
  let d = Infinity;
  for (const s of segs) d = Math.min(d, refUnsigned(s, px, py));
  return refWinding(segs, px, py) !== 0 ? -d : d;
}

export function pack(s) {
  const flags = (s.fs + 1) + 3 * (s.fe + 1);
  if (s.t === 'L') {
    const dx = s.bx - s.ax, dy = s.by - s.ay, l = Math.hypot(dx, dy);
    return [(s.ax + s.bx) / 2, (s.ay + s.by) / 2, dx / l, dy / l, 0, l / 2, 0, flags];
  }
  const mid = s.a0 + s.sweep / 2, half = Math.abs(s.sweep) / 2, g = Math.sign(s.sweep);
  const k = g / s.r;
  return [s.cx + s.r * Math.cos(mid), s.cy + s.r * Math.sin(mid), -Math.sin(mid) * g, Math.cos(mid) * g, k, s.r * Math.sin(half), (1 - Math.cos(half)) / k, flags];
}

export function evalPacked(d, o, px, py, out) {
  const f = Math.fround;
  const ux = f(px - d[o]), uy = f(py - d[o + 1]), tx = d[o + 2], ty = d[o + 3], k = d[o + 4], hc = d[o + 5], ye = d[o + 6], fl = d[o + 7];
  const x = f(ux * tx + uy * ty), y = f(tx * uy - ty * ux), ax = Math.abs(x), uu = f(x * x + y * y);
  const s = f(f(k * uu - 2 * y) / f(1 + Math.sqrt(Math.max(0, f(1 - 2 * k * y + k * k * uu)))));
  let d2 = f(s * s), sg = s < 0 ? -1 : 1;
  if (f(f(1 - k * ye) * ax) > f(hc * f(1 - k * y))) {
    const vx = f(ax - hc), vy = f(y - ye);
    d2 = f(vx * vx + vy * vy);
    const c = x > 0 ? Math.floor(fl / 3) - 1 : (fl % 3) - 1;
    sg = c !== 0 ? c : (f(f(f(1 - k * ye) * vy) - f(f(k * hc) * vx)) > 0 ? -1 : 1);
  }
  out[0] = d2; out[1] = sg;
}

const packedDist = (() => { const o = [0, 0]; return (d, off, x, y) => { evalPacked(d, off, x, y, o); return Math.sqrt(o[0]); }; })();

export function buildGrid(segs, opt = {}) {
  const res = opt.res ?? 64, sub = opt.sub ?? 2, cap = opt.cap ?? 24, padFrac = opt.pad ?? 0.25, texW = opt.texW ?? 1024;
  const [bx0, by0, bx1, by1] = bbox(segs);
  const size = Math.max(bx1 - bx0, by1 - by0), pad = size * padFrac;
  const gx0 = bx0 - pad, gy0 = by0 - pad, gw = bx1 - bx0 + 2 * pad, gh = by1 - by0 + 2 * pad;
  const cell = Math.max(gw, gh) / res;
  const nx = Math.max(1, Math.ceil(gw / cell - 1e-9)), ny = Math.max(1, Math.ceil(gh / cell - 1e-9));
  const packed = new Float32Array(segs.length * 8);
  segs.forEach((s, i) => packed.set(pack(s), i * 8));

  const fine = 1 << sub, lists = new Array(nx * ny), dmin = new Float64Array(nx * ny);
  for (let i = 0; i < lists.length; i++) lists[i] = new Set();
  const top = Math.max(nx, ny) * fine;
  let levels = 0; while ((1 << levels) < top) levels++;
  const rootSize = cell / fine * (1 << levels);
  const all = Int32Array.from(segs, (_, i) => i);
  const dist = new Float64Array(segs.length);
  let distEvals = 0;

  const descend = (x0, y0, sz, cand, depth) => {
    if (x0 >= gx0 + nx * cell - 1e-12 || y0 >= gy0 + ny * cell - 1e-12) return;
    const cx = x0 + sz / 2, cy = y0 + sz / 2, r = sz * Math.SQRT1_2;
    let m = Infinity;
    for (let i = 0; i < cand.length; i++) { const d = packedDist(packed, cand[i] * 8, cx, cy); dist[cand[i]] = d; if (d < m) m = d; }
    distEvals += cand.length;
    const keep = [];
    const lim = m + 2 * r * 1.0001 + 1e-7 * size;
    for (let i = 0; i < cand.length; i++) if (dist[cand[i]] <= lim) keep.push(cand[i]);
    if (depth === levels) {
      const ix = Math.floor((cx - gx0) / cell), iy = Math.floor((cy - gy0) / cell);
      const L = lists[ix + iy * nx];
      for (const k of keep) L.add(k);
      return;
    }
    const h = sz / 2, kc = Int32Array.from(keep);
    descend(x0, y0, h, kc, depth + 1); descend(x0 + h, y0, h, kc, depth + 1);
    descend(x0, y0 + h, h, kc, depth + 1); descend(x0 + h, y0 + h, h, kc, depth + 1);
  };
  descend(gx0, gy0, rootSize, all, 0);

  const r = cell * Math.SQRT1_2;
  const cells = new Float32Array(nx * ny * 4);
  let total = 0, far = 0, maxLen = 0;
  const hist = new Map();
  const flat = [];
  const starts = new Int32Array(nx * ny);
  for (let iy = 0; iy < ny; iy++) for (let ix = 0; ix < nx; ix++) {
    const i = ix + iy * nx, cx = gx0 + (ix + 0.5) * cell, cy = gy0 + (iy + 0.5) * cell;
    let m = Infinity;
    for (const k of lists[i]) m = Math.min(m, refUnsigned(segs[k], cx, cy));
    dmin[i] = m;
    let n = lists[i].size;
    if (n > cap && m > r * 1.5) {
      const inside = refWinding(segs, cx, cy) !== 0;
      cells[i * 4] = 0; cells[i * 4 + 1] = 0; cells[i * 4 + 2] = (inside ? -1 : 1) * m * (1 - 1e-5); far++;
      n = 0;
    } else {
      starts[i] = flat.length; cells[i * 4 + 1] = n;
      let b2 = Infinity, bs = 1; const o2 = [0, 0];
      for (const k of lists[i]) { flat.push(k); evalPacked(packed, k * 8, Math.fround(cx), Math.fround(cy), o2); if (o2[0] < b2) { b2 = o2[0]; bs = o2[1]; } }
      cells[i * 4 + 2] = bs * m * (1 - 1e-5);
      total += n; maxLen = Math.max(maxLen, n);
    }
    hist.set(n, (hist.get(n) || 0) + 1);
  }
  const headerTexels = nx * ny, texels = headerTexels + flat.length * 2;
  const texH = Math.ceil(texels / texW);
  const data = new Float32Array(texW * texH * 4);
  for (let i = 0; i < nx * ny; i++) {
    data[i * 4] = headerTexels + starts[i] * 2; data[i * 4 + 1] = cells[i * 4 + 1]; data[i * 4 + 2] = cells[i * 4 + 2];
  }
  for (let j = 0; j < flat.length; j++) data.set(packed.subarray(flat[j] * 8, flat[j] * 8 + 8), (headerTexels + j * 2) * 4);
  return {
    data, texW, texH, nx, ny, cell, gx0, gy0, bb: [bx0, by0, bx1, by1], packed, nSegs: segs.length, starts, flat, cellMeta: cells, pad,
    stats: { cells: nx * ny, total, mean: total / (nx * ny - far || 1), maxLen, far, texels, bytes: texels * 16, distEvals, hist: [...hist.entries()].sort((a, b) => a[0] - b[0]) },
  };
}

const tmp = [0, 0];
export function evalGrid(g, px, py, counter) {
  const f = Math.fround;
  px = f(px); py = f(py);
  const gx = f(f(px - f(g.gx0)) / f(g.cell)), gy = f(f(py - f(g.gy0)) / f(g.cell));
  if (gx < 0 || gy < 0 || gx >= g.nx || gy >= g.ny) {
    const [x0, y0, x1, y1] = g.bb;
    const dx = Math.max(x0 - px, px - x1, 0), dy = Math.max(y0 - py, py - y1, 0);
    return Math.hypot(dx, dy);
  }
  const ix = Math.floor(gx), iy = Math.floor(gy), c = (ix + iy * g.nx) * 4, d = g.data;
  const n = d[c + 1];
  if (counter) counter.n += n;
  if (n === 0) {
    const cx = g.gx0 + (ix + 0.5) * g.cell, cy = g.gy0 + (iy + 0.5) * g.cell, D = d[c + 2];
    return Math.sign(D) * (Math.abs(D) - Math.hypot(px - cx, py - cy));
  }
  let best = Infinity, sg = 1, o = d[c] * 4;
  for (let i = 0; i < n; i++, o += 8) { evalPacked(d, o, px, py, tmp); if (tmp[0] < best) { best = tmp[0]; sg = tmp[1]; } }
  return sg * Math.sqrt(best);
}

export function evalBrutePacked(g, px, py) {
  let best = Infinity, sg = 1;
  for (let i = 0; i < g.nSegs; i++) { evalPacked(g.packed, i * 8, Math.fround(px), Math.fround(py), tmp); if (tmp[0] < best) { best = tmp[0]; sg = tmp[1]; } }
  return sg * Math.sqrt(best);
}

export function packIndexed(g, texW = 1024) {
  const nc = g.nx * g.ny;
  let idxTexels = 0; const st = new Int32Array(nc);
  for (let i = 0; i < nc; i++) { st[i] = idxTexels; idxTexels += Math.ceil(g.cellMeta[i * 4 + 1] / 4); }
  const segBase = nc + idxTexels, texels = segBase + g.nSegs * 2, texH = Math.ceil(texels / texW);
  const data = new Float32Array(texW * texH * 4);
  for (let i = 0; i < nc; i++) {
    const n = g.cellMeta[i * 4 + 1];
    data[i * 4] = nc + st[i]; data[i * 4 + 1] = n; data[i * 4 + 2] = g.cellMeta[i * 4 + 2];
    for (let j = 0; j < n; j++) data[(nc + st[i]) * 4 + j] = segBase + 2 * g.flat[g.starts[i] + j];
  }
  data.set(g.packed, segBase * 4);
  return { data, texW, texH, segBase, texels, bytes: texels * 16 };
}

export function windingExact(segs, px, py) {
  let w = 0;
  for (const s of segs) {
    const a = segStart(s), b = segEnd(s);
    const ax = a[0] - px, ay = a[1] - py, bx = b[0] - px, by = b[1] - py;
    w += Math.atan2(ax * by - ay * bx, ax * bx + ay * by);
    if (s.t === 'A') {
      const inCircle = Math.hypot(px - s.cx, py - s.cy) < s.r;
      const side = (b[0] - a[0]) * (py - a[1]) - (b[1] - a[1]) * (px - a[0]);
      if (inCircle && (s.sweep > 0 ? side < 0 : side > 0)) w += s.sweep > 0 ? TAU : -TAU;
    }
  }
  return Math.round(w / TAU);
}
