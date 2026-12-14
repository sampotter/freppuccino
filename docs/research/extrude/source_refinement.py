import heapq
import json
from pathlib import Path
from time import perf_counter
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


def bounds(h, p):
    cp = h[:, :2] / h[:, 2:3]
    low, high = np.min(cp, axis=0), np.max(cp, axis=0)
    lower = np.linalg.norm(np.maximum(np.maximum(low-p, p-high), 0))
    samples = evaluate(h, np.array([0, 0.5, 1]))
    upper = np.min(np.linalg.norm(samples-p, axis=1))
    return float(lower), float(upper)


def distance_interval(h, p, tolerance):
    lower, upper = bounds(h, p)
    heap = [(lower, 0, h)]
    work = 1
    while heap and upper-heap[0][0] > tolerance:
        lb, _, curve = heapq.heappop(heap)
        if lb >= upper:
            continue
        for child in split(curve):
            lo, hi = bounds(child, p)
            upper = min(upper, hi)
            work += 1
            if lo <= upper:
                heapq.heappush(heap, (lo, work, child))
        if work > 100000:
            raise RuntimeError('Work budget exhausted')
    lower = min(upper, heap[0][0]) if heap else upper
    return lower, upper, work


def homogeneous(points, weights):
    p, w = np.array(points, dtype=float), np.array(weights, dtype=float)
    return np.column_stack((p * w[:, None], w))


fixtures = {
    's_curve': homogeneous([[0,0],[0,10],[1,-10],[1,0]], [1,1,1,1]),
    'weighted_cubic': homogeneous([[0,0],[0,10],[1,-10],[1,0]], [1,.01,100,1]),
    'closed_cubic': homogeneous([[0,0],[2,3],[-2,3],[0,0]], [1,1,1,1]),
}
rng = np.random.default_rng(6508)
results = []
for name, h in fixtures.items():
    samples = evaluate(h, np.linspace(0,1,200001))
    near = evaluate(h, rng.uniform(0,1,50)) + rng.normal(size=(50,2))*.001
    far = rng.uniform([-3,-5],[4,5],size=(50,2))
    queries = np.vstack((near, far))
    work, widths, reference_excess, upper_minus_reference = [], [], [], []
    t0 = perf_counter()
    intervals = [distance_interval(h,p,.001) for p in queries]
    elapsed = perf_counter()-t0
    for p,(lo,hi,n) in zip(queries,intervals):
        sampled = float(np.min(np.linalg.norm(samples-p,axis=1)))
        work.append(n)
        widths.append(hi-lo)
        reference_excess.append(max(lo-sampled,0))
        upper_minus_reference.append(hi-sampled)
    results.append(dict(name=name,queries=len(queries),tolerance=.001,median_nodes=float(np.median(work)),p95_nodes=float(np.percentile(work,95)),max_nodes=max(work),max_interval_width=max(widths),max_lower_exceeds_dense_sample=max(reference_excess),max_upper_minus_dense_sample=max(upper_minus_reference),min_upper_minus_dense_sample=min(upper_minus_reference),python_query_seconds=elapsed))
out = dict(seed=6508,arithmetic='float64 without outward rounding',reference='200001 uniform parameter samples; sampled minimum is an upper bound, not exact distance',results=results)
Path(__file__).with_name('source_refinement_results.json').write_text(json.dumps(out,indent=2)+'\n')
print(json.dumps(out,indent=2))
