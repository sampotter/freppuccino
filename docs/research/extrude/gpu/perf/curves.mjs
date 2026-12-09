import { line, biarc, rng, refUnsigned, bbox, pack } from '../profile.mjs';

const TAU = Math.PI * 2;

export function bsplineLoop(n, R, rough, seed, cx = 0, cy = 0, ccw = true) {
  const rnd = rng(seed), P = [];
  for (let i = 0; i < n; i++) {
    const a = (ccw ? i : n - i) / n * TAU, r = R * (1 - rough + 2 * rough * rnd());
    P.push([cx + r * Math.cos(a), cy + r * Math.sin(a)]);
  }
  const spans = [];
  for (let i = 0; i < n; i++) {
    const p0 = P[i], p1 = P[(i + 1) % n], p2 = P[(i + 2) % n], p3 = P[(i + 3) % n];
    const m = (a, b, c, wa, wb, wc) => [(a[0] * wa + b[0] * wb + c[0] * wc) / 6, (a[1] * wa + b[1] * wb + c[1] * wc) / 6];
    spans.push([m(p0, p1, p2, 1, 4, 1), m(p1, p2, p2, 4, 2, 0), m(p1, p2, p2, 2, 4, 0), m(p1, p2, p3, 1, 4, 1)]);
  }
  return spans;
}

export const curves = {
  blob12: () => [bsplineLoop(12, 1, 0.22, 5)],
  blob40: () => [bsplineLoop(40, 1, 0.12, 9)],
  ring60: () => [bsplineLoop(60, 1, 0.06, 21), bsplineLoop(24, 0.55, 0.1, 33, 0.03, -0.02, false)],
};

export function split(b, t = 0.5) {
  const l = (p, q) => [p[0] + (q[0] - p[0]) * t, p[1] + (q[1] - p[1]) * t];
  const a = l(b[0], b[1]), m = l(b[1], b[2]), c = l(b[2], b[3]), d = l(a, m), e = l(m, c), f = l(d, e);
  return [[b[0], a, d, f], [f, e, c, b[3]]];
}
export function sub(b, t0, t1) {
  const r = split(b, t1)[0];
  return t0 <= 0 ? r : split(r, t0 / t1)[1];
}
export function evalBez(b, t) {
  const s = 1 - t, a = s * s * s, c = 3 * s * s * t, d = 3 * s * t * t, e = t * t * t;
  return [a * b[0][0] + c * b[1][0] + d * b[2][0] + e * b[3][0], a * b[0][1] + c * b[1][1] + d * b[2][1] + e * b[3][1]];
}
function tangents(b) {
  const n = (x, y) => { const l = Math.hypot(x, y); return [x / l, y / l]; };
  let t0 = [b[1][0] - b[0][0], b[1][1] - b[0][1]];
  if (Math.hypot(...t0) < 1e-12) t0 = [b[2][0] - b[0][0], b[2][1] - b[0][1]];
  let t1 = [b[3][0] - b[2][0], b[3][1] - b[2][1]];
  if (Math.hypot(...t1) < 1e-12) t1 = [b[3][0] - b[1][0], b[3][1] - b[1][1]];
  return [n(...t0), n(...t1)];
}
function segDist(p, a, b) {
  const bx = b[0] - a[0], by = b[1] - a[1], px = p[0] - a[0], py = p[1] - a[1], l2 = bx * bx + by * by;
  const h = l2 > 0 ? Math.min(1, Math.max(0, (px * bx + py * by) / l2)) : 0;
  return Math.hypot(px - bx * h, py - by * h);
}

export function shippedChords(loops, tol) {
  const eps = 0.7 * tol;
  return loops.map(spans => {
    const pts = [];
    const rec = b => {
      const d = Math.max(segDist(b[1], b[0], b[3]), segDist(b[2], b[0], b[3]));
      if (d <= eps) { pts.push(b[3]); return; }
      const [l, r] = split(b); rec(l); rec(r);
    };
    pts.push(spans[0][0]);
    for (const s of spans) rec(s);
    const segs = [];
    for (let i = 0; i < pts.length - 1; i++) segs.push(line(pts[i][0], pts[i][1], pts[i + 1][0], pts[i + 1][1]));
    return segs;
  });
}

const SAMPLES = 24;
function chordErr(b) {
  let e = 0;
  for (let i = 1; i < SAMPLES; i++) e = Math.max(e, segDist(evalBez(b, i / SAMPLES), b[0], b[3]));
  return e;
}
function biarcOf(b) {
  const [t0, t1] = tangents(b);
  return biarc(b[0], t0, b[3], t1);
}
function biarcErr(b, arcs) {
  if (arcs.some(a => a.t === 'A' && (!isFinite(a.r) || Math.abs(a.sweep) > Math.PI * 0.9))) return Infinity;
  let e = 0;
  for (let i = 1; i < SAMPLES; i++) { const p = evalBez(b, i / SAMPLES); e = Math.max(e, Math.min(refUnsigned(arcs[0], p[0], p[1]), refUnsigned(arcs[1], p[0], p[1]))); }
  return e;
}

function greedy(loops, eps, make, err) {
  return loops.map(spans => {
    const out = [];
    for (const s of spans) {
      let t0 = 0;
      while (t0 < 1 - 1e-12) {
        let piece = sub(s, t0, 1), fit = make(piece), t1 = 1;
        if (err(piece, fit) > eps) {
          let lo = t0, hi = 1;
          for (let k = 0; k < 14; k++) { const mid = (lo + hi) / 2, c = sub(s, t0, mid); if (err(c, make(c)) <= eps) lo = mid; else hi = mid; }
          t1 = lo; piece = sub(s, t0, t1); fit = make(piece);
        }
        out.push(...fit);
        t0 = t1;
      }
    }
    for (let i = 0; i < out.length; i++) {
      const a = out[i], nx = out[(i + 1) % out.length];
      const s = nx.t === 'L' ? [nx.ax, nx.ay] : [nx.cx + nx.r * Math.cos(nx.a0), nx.cy + nx.r * Math.sin(nx.a0)];
      if (a.t === 'L') { a.bx = s[0]; a.by = s[1]; }
    }
    return out;
  });
}
function bisect(loops, eps, make, err) {
  return loops.map(spans => {
    const out = [];
    const rec = b => { const f = make(b); if (err(b, f) <= eps) { out.push(...f); return; } const [l, r] = split(b); rec(l); rec(r); };
    for (const s of spans) rec(s);
    return out;
  });
}
const mkChord = b => [line(b[0][0], b[0][1], b[3][0], b[3][1])];

export const fits = {
  shipped: (loops, tol) => shippedChords(loops, tol),
  chordsGreedy: (loops, tol) => greedy(loops, 0.7 * tol, mkChord, chordErr),
  biarcBisect: (loops, tol) => bisect(loops, 0.7 * tol, biarcOf, biarcErr),
  biarcGreedy: (loops, tol) => greedy(loops, 0.7 * tol, biarcOf, biarcErr),
};

export function deviation(loops, fitted, perSpan = 200) {
  let e = 0;
  loops.forEach((spans, li) => {
    const segs = fitted[li], boxes = segs.map(s => bbox([s]));
    for (const s of spans) for (let i = 0; i <= perSpan; i++) {
      const p = evalBez(s, i / perSpan);
      let d = Infinity;
      for (let k = 0; k < segs.length; k++) {
        const b = boxes[k], dx = Math.max(b[0] - p[0], p[0] - b[2], 0), dy = Math.max(b[1] - p[1], p[1] - b[3], 0);
        if (dx * dx + dy * dy >= d * d) continue;
        d = Math.min(d, refUnsigned(segs[k], p[0], p[1]));
      }
      e = Math.max(e, d);
    }
  });
  return e;
}

export function buildBvh(segs, leafSize = 2) {
  const boxes = segs.map(s => bbox([s])), nodes = [];
  const rec = idx => {
    const me = nodes.length;
    let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity, cx0 = Infinity, cy0 = Infinity, cx1 = -Infinity, cy1 = -Infinity;
    for (const i of idx) {
      const b = boxes[i]; x0 = Math.min(x0, b[0]); y0 = Math.min(y0, b[1]); x1 = Math.max(x1, b[2]); y1 = Math.max(y1, b[3]);
      const mx = (b[0] + b[2]) / 2, my = (b[1] + b[3]) / 2; cx0 = Math.min(cx0, mx); cy0 = Math.min(cy0, my); cx1 = Math.max(cx1, mx); cy1 = Math.max(cy1, my);
    }
    const n = { box: [x0, y0, x1, y1], skip: 0, leaf: null, right: 0 };
    nodes.push(n);
    if (idx.length <= leafSize) n.leaf = idx;
    else {
      const ax = cx1 - cx0 > cy1 - cy0 ? 0 : 1;
      const sorted = idx.slice().sort((a, b) => (boxes[a][ax] + boxes[a][ax + 2]) - (boxes[b][ax] + boxes[b][ax + 2]));
      const h = sorted.length >> 1;
      rec(sorted.slice(0, h)); n.right = nodes.length; rec(sorted.slice(h));
    }
    n.skip = nodes.length;
  };
  rec(segs.map((_, i) => i));
  return nodes;
}

export function packScene(segs, g, nodes, texW = 1024) {
  const nc = g.nx * g.ny, counts = new Int32Array(nc);
  let listLen = 0;
  for (let i = 0; i < nc; i++) { counts[i] = g.cellMeta[i * 4 + 1]; listLen += counts[i]; }
  const segBase = 0, cellBase = 2 * segs.length, listBase = cellBase + nc, bvhBase = listBase + Math.ceil(listLen / 4);
  const texels = bvhBase + 2 * nodes.length, texH = Math.ceil(texels / texW), data = new Float32Array(texW * texH * 4);
  segs.forEach((s, i) => data.set(pack(s), i * 8));
  let e = 0, maxList = 0;
  for (let i = 0; i < nc; i++) {
    const cx = g.gx0 + ((i % g.nx) + 0.5) * g.cell, cy = g.gy0 + (Math.floor(i / g.nx) + 0.5) * g.cell;
    let seed = 0, best = Infinity;
    for (let j = 0; j < counts[i]; j++) { const k = g.flat[g.starts[i] + j], d = refUnsigned(segs[k], cx, cy); if (d < best) { best = d; seed = k; } }
    data.set([e, counts[i], seed, 0], (cellBase + i) * 4);
    for (let j = 0; j < counts[i]; j++) data[listBase * 4 + e + j] = g.flat[g.starts[i] + j];
    e += counts[i]; maxList = Math.max(maxList, counts[i]);
  }
  nodes.forEach((n, i) => {
    data.set(n.box, (bvhBase + 2 * i) * 4);
    data.set([n.skip, n.leaf ? n.leaf.length : 0, n.leaf ? n.leaf[0] : n.right, n.leaf && n.leaf.length > 1 ? n.leaf[1] : 0], (bvhBase + 2 * i + 1) * 4);
  });
  return { data, texW, texH, segBase, cellBase, listBase, bvhBase, nodeCount: nodes.length, texels, meanList: listLen / nc, maxList };
}
