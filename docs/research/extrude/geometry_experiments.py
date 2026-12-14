import json
import math
from pathlib import Path
import numpy as np


def evaluate(h, t):
    q = np.broadcast_to(h, (len(t), *h.shape)).copy()
    for k in range(len(h) - 1, 0, -1):
        q[:, :k] = (1 - t[:, None, None]) * q[:, :k] + t[:, None, None] * q[:, 1:k + 1]
    return q[:, 0, :2] / q[:, 0, 2:3]


def split(h):
    q = h.copy()
    left, right = [q[0]], [q[-1]]
    for k in range(len(h) - 1, 0, -1):
        q = (q[:k] + q[1:k + 1]) * 0.5
        left.append(q[0])
        right.append(q[-1])
    return np.array(left), np.array(right[::-1])


def segment_distance(p, a, b):
    ab = b - a
    den = np.dot(ab, ab)
    t = np.zeros(len(p)) if den == 0 else np.clip((p - a) @ ab / den, 0, 1)
    return np.linalg.norm(p - (a + t[:, None] * ab), axis=1)


def flatten(h, tolerance):
    leaves, stack = [], [(h, 0)]
    while stack:
        q, depth = stack.pop()
        p = q[:, :2] / q[:, 2:3]
        bound = float(np.max(segment_distance(p, p[0], p[-1])))
        if bound <= tolerance:
            leaves.append((q, bound, depth))
        elif depth >= 40:
            raise RuntimeError('Unresolved subdivision')
        else:
            a, b = split(q)
            stack.extend([(b, depth + 1), (a, depth + 1)])
    return leaves


def homogeneous(points, weights):
    p, w = np.array(points, dtype=float), np.array(weights, dtype=float)
    return np.column_stack((p * w[:, None], w))


rng = np.random.default_rng(6507)
fixtures = {
    's_curve': homogeneous([[0, 0], [0, 10], [1, -10], [1, 0]], [1, 1, 1, 1]),
    'quarter_circle': homogeneous([[1, 0], [1, 1], [0, 1]], [1, math.sqrt(0.5), 1]),
    'weighted_cubic': homogeneous([[0, 0], [0, 10], [1, -10], [1, 0]], [1, 0.01, 100, 1]),
    'closed_cubic': homogeneous([[0, 0], [2, 3], [-2, 3], [0, 0]], [1, 1, 1, 1]),
    'collinear_reversal': homogeneous([[0, 0], [10, 0], [-10, 0], [1, 0]], [1, 1, 1, 1]),
}
for i in range(20):
    degree = int(rng.integers(2, 8))
    fixtures[f'random_{i}'] = homogeneous(rng.normal(size=(degree + 1, 2)) * 10, 10 ** rng.uniform(-2, 2, degree + 1))

rows = []
for name, h in fixtures.items():
    for tolerance in [0.1, 0.01, 0.001]:
        leaves = flatten(h, tolerance)
        measured = 0.0
        ratio = 0.0
        for q, bound, depth in leaves:
            p = q[:, :2] / q[:, 2:3]
            err = float(np.max(segment_distance(evaluate(q, np.linspace(0, 1, 257)), p[0], p[-1])))
            measured = max(measured, err)
            ratio = max(ratio, err / bound if bound else 0)
        rows.append(dict(name=name, tolerance=tolerance, segments=len(leaves), max_capsule_bound=max(x[1] for x in leaves), sampled_curve_to_polyline_upper=measured, max_measured_to_certificate_ratio=ratio, max_depth=max(x[2] for x in leaves)))

s = fixtures['s_curve']
sample = evaluate(s, np.linspace(0, 1, 100001))
x = y = 0.1
r = 0.1
bilinear = (1-x)*(1-y)*(-r) + x*(1-y)*(1-r) + (1-x)*y*(1-r) + x*y*(math.sqrt(2)-r)
true_distance = math.hypot(x, y)-r
out = dict(seed=6507, dtype='float64', numpy=np.__version__, flattening=rows, counterexamples={
    'midpoint_s_curve': dict(midpoint_error=float(abs(evaluate(s, np.array([0.5]))[0, 1])), dense_error=float(np.max(abs(sample[:, 1])))),
    'bilinear_circle': dict(point=[x,y], radius=r, grid_cell=[0,1,0,1], interpolated=bilinear, exact=true_distance, step_overestimate_factor=bilinear/true_distance, gradient_norm_at_origin=math.sqrt(2)),
    'internal_boundary': dict(rectangles=[[-2,-1,0.5,1],[-0.5,-1,2,1]], point=[0.5,0], raw_edge_distance=0, union_signed_distance=-1),
    'small_hole': dict(annulus_radii=[1,0.0005], approximation_disk_radius=1, point=[0,0], annulus_signed_distance=0.0005, disk_signed_distance=-1, solid_set_hausdorff=0.0005)
})
path = Path(__file__).with_name('geometry_results.json')
path.write_text(json.dumps(out, indent=2) + '\n')
print(json.dumps({k:v for k,v in out.items() if k != 'flattening'}, indent=2))
print(json.dumps([r for r in rows if not r['name'].startswith('random')], indent=2))
print('Total configurations:', len(rows), 'largest certificate ratio:', max(r['max_measured_to_certificate_ratio'] for r in rows))
