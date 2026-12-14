# FExtrude performance: specification

Date: 2026-12-08. Applies to `extrude-65` at `a6224ac` (PR #76, version 0.3.0). Background: [extrude-plan.md](extrude-plan.md), [extrude-research.md](extrude-research.md). Proof of concept and raw results for this document: [research/extrude/gpu/perf/](research/extrude/gpu/perf/).

Nothing in this document is implemented in the plugin.

## 1. Summary

Free-form profiles are slow for two independent reasons, and each needs its own fix.

| | Cause | Fix | Measured effect alone |
|---|---|---|---|
| A | Outside the padded grid, `sdProfile` evaluates every segment of the profile | An exact bounding-box hierarchy for those queries | 2.4x to 4.2x in a single-object view, 7x to 14x with a second object in the scene |
| B | Free-form spans become chords: 1000 to 2600 segments at a tolerance of 1e-5 of the profile size, with 27 to 38 candidates per grid cell on average | Certified biarc fitting: 4.5x to 7.5x fewer segments, 5 to 8 candidates per cell | 4.5x to 6.2x in a single-object view, 4.9x to 8x with a second object |

Together: **10x to 15x** in a single-object view and **28x to 42x** with a second object, at 4K, tolerance 1e-5 of the profile size (section 2). The B figures come from a sampled, greedy fit in a standalone page. They show what arc fitting can deliver; the certified fitter specified here will produce somewhat more segments (section 2.2), and its counts and speed are targets until the certificate exists. Both changes keep the field exact. A is designed to return the same values as today's shader and did so at every sampled point; that is empirical evidence, and section 3.1 states the numerical bound the implementation must establish. B changes only which line/arc boundary is stored, within the same tolerance budget as today.

Implement A first. It is small, touches no geometry, and speeds up every existing object including the ones already saved. B follows.

Not the cause: segments are not baked into shader source. They are read from the scene data texture, and the shader source is the same for every profile.

## 2. Evidence

### 2.1 What the shipped code does

- `ExtrudeBuilder.AddPiece` keeps native lines and arcs exact and sends every other Bezier span to `Flatten`, which halves the span until all control points are within `0.7 tol` of the chord.
- `ProfileField` builds a candidate grid over the bounding box plus 25%, with `clamp(8 sqrt(N), 32, 128)` cells on the longer side.
- `sdProfile` in `FrepShaderGen.ExtrudeLib` uses the cell list inside the grid and otherwise loops over all `g.w` segments. `ProfileField.Distance` does the same on the CPU.
- A ray evaluates `sdProfile` at every march step for every extrusion in the scene, wherever the step is. Steps whose XY position is outside the padded box take the full loop.

### 2.2 Segment counts

Three closed periodic cubic B-spline profiles (12, 40 and 60+24 control points; the third has a hole), profile size 2. "Shipped" reproduces `Flatten`. "Biarc" is the fitter of section 4 with a sampled error check in place of the certificate. Tolerance is relative to the profile size; 1e-5 corresponds to Rhino's default 0.001 on a 100-unit part.

| Profile | Tolerance | Shipped chords | Mean / max cell list | Biarc, bisection | Biarc, greedy | Mean / max cell list (greedy) |
|---|---:|---:|---:|---:|---:|---:|
| blob12 | 1e-4 | 313 | 9.0 / 68 | 88 | 70 | 3.8 / 17 |
| blob12 | 1e-5 | 1006 | 26.5 / 235 | 174 | 136 | 5.3 / 26 |
| blob12 | 1e-6 | 2815 | 72.3 / 569 | 350 | 268 | 8.1 / 45 |
| blob40 | 1e-4 | 619 | 12.9 / 61 | 238 | 200 | 5.1 / 24 |
| blob40 | 1e-5 | 1928 | 37.9 / 177 | 500 | 370 | 7.7 / 36 |
| blob40 | 1e-6 | 5977 | 115.8 / 612 | 1018 | 732 | 14.2 / 63 |
| ring60 | 1e-4 | 840 | 12.1 / 49 | 322 | 312 | 5.0 / 22 |
| ring60 | 1e-5 | 2559 | 34.3 / 129 | 652 | 556 | 8.1 / 37 |
| ring60 | 1e-6 | 8015 | 104.9 / 435 | 1370 | 1082 | 14.8 / 71 |

- Chord counts grow by about 3x per decade of tolerance (error is second order in segment length); arc counts by about 2x (third order).
- The shipped chords deviate by 0.52 tol where 0.7 tol is allowed: the control-polygon test and the halving are conservative, so the count is about 1.7x what a chord fit needs.
- The biarc columns are not the fitter of section 4. They accept a piece on 24 samples per piece, allow sweeps up to 0.9 pi, and in one run the dense check found a deviation of 0.707 tol against the 0.7 share. The specified fitter is certified, bisecting, and limited to pi / 2; expect counts at or above the bisection column.
- Dense chords also inflate the grid lists, because many chords are nearly equidistant from any interior cell. This is the cost inside the grid.

### 2.3 Frame times

WebGL2 through ANGLE/D3D11, NVIDIA RTX 5070 Ti Laptop, 3840 x 2160, readback-synchronized wall clock, best of 3 batches. The fragment shader is a port of the shipped `profileSeg`, `profileInside`, `sdProfile` and `sdExtrude`, with the shipped data layout (indexed lists, separate positive and negative minima, parity fallback on ties), 256 march steps and 4 normal taps. "Solo" is one extrusion in a tight bounding sphere. "Scene" adds a sphere 3.4 units away and a bounding sphere around both, which is what any second object does to the rays. Milliseconds per frame, three-quarter view. Top views keep the same ordering with smaller solo ratios (A + B is 7x to 11x there); see the raw results.

| Profile, tolerance | View | Shipped | A only | B only | A + B |
|---|---|---:|---:|---:|---:|
| blob12, 1e-5 | solo | 20.9 | 8.9 | 3.4 | 2.1 |
| | scene | 90.1 | 12.1 | 11.2 | 3.2 |
| blob40, 1e-5 | solo | 31.5 | 12.4 | 6.4 | 3.1 |
| | scene | 171.5 | 15.8 | 30.3 | 5.2 |
| ring60, 1e-5 | solo | 47.6 | 11.2 | 10.5 | 3.2 |
| | scene | 246.6 | 17.2 | 50.3 | 5.9 |
| blob12, 1e-4 | solo | 6.4 | 3.3 | 2.2 | 1.7 |
| | scene | 25.6 | 5.9 | 5.9 | 2.4 |
| blob40, 1e-4 | solo | 10.6 | 4.3 | 3.7 | 2.1 |
| | scene | 55.1 | 7.2 | 16.3 | 4.0 |
| ring60, 1e-4 | solo | 14.9 | 4.1 | 5.6 | 2.4 |
| | scene | 72.0 | 7.5 | 25.8 | 4.4 |

Segment evaluations per march step (a hierarchy node test counted as half an evaluation), blob40 at 1e-5: shipped 148 solo and 1466 scene; A only 41 and 69; A + B 9 and 24.

Field check, on a 256 x 256 lattice covering four times the profile size, so mostly outside the grid:

- The hierarchy path returned the same float32 value as the full loop at every one of 65,536 samples, for chord and arc versions of two profiles.
- Maximum error against a float64 reference was 5.5e-7 to 7.5e-7 of the profile size on eleven of twelve runs and 3.5e-6 on one arc profile, with no sign differences. The error is the same with and without the hierarchy; it belongs to float32 segment evaluation far from the profile.

Differences between the PoC and this specification: the timed arc profiles are the greedy sampled fit; hierarchy boxes are rounded to nearest float32 and not widened; the equality check compares values with `!==`, so it does not distinguish signed zeros; sign comparisons skip points whose reference distance is below 1e-6 of the size. The grid matches the shipped builder (same resolution rule, 4 x 4 sub-cells per cell, no list cap).

Limits of this evidence: one discrete GPU, one backend, a standalone page and not the plugin; the biarc counts use a sampled error check; polynomial cubic spans only (no rational spans); a single extrusion. Section 6 turns the claims into gates on the real plugin.

### 2.4 Alternatives measured and dropped

- **Ordered traversal with a stack** (nearest child first): between 9% faster and 30% slower than the stackless traversal with a seed, slower in most runs, and it needs a local array. Dropped.
- **Using the hierarchy inside the grid for long cell lists** (threshold 32 and 96): no gain, up to 37% slower on chord profiles. The lists stay as they are.
- **Greedy fitting** (longest feasible piece by search): 3% to 28% fewer arcs than bisection. Optional refinement; bisection first because it is deterministic and simple.

## 3. Change A: exact hierarchy outside the grid

### 3.1 Contract

Goal: for every query point, `sdProfile` and `ProfileField.Distance` return the value the full loop returns today, in their respective arithmetic. No proxy, no bound, no change in sign handling. Only the set of segments evaluated changes.

Sufficient condition. The result depends on `best = min(pos, neg)`, on the comparison `pos < neg`, and on the tie test `|pos - neg| <= 2e-5 best + tieAbs`. All three are unchanged if every segment whose computed `d2` satisfies `d2 <= best (1 + 2e-5) + tieAbs` is evaluated, where `best` is the final minimum.

What has to be established. For a node about to be skipped, the traversal must hold a conservative lower bound `L2` on the computed `d2` of every segment in that node, and an upper bound `U` enclosing every distance that could affect the actual floating-point tie predicate at the running minimum `cur >= best`. The real-arithmetic threshold is `cur (1 + 2e-5) + tieAbs`; `U` must also cover rounding in the subtraction, multiplication, addition and comparison used by the original predicate. It may skip only when `L2 > U`.

- `L2` comes from the computed box distance minus bounds on two errors: the arithmetic of the box test and of the threshold, and the forward error of `profileSeg` for the encoded data (float32 on the GPU, double on the CPU). The second covers the subtraction `p - M`, the tangent as stored (not exactly unit length), the curvature form including the square root and the cancellation in `k r2 - 2 y`, and the endpoint branch. It may depend on per-profile quantities such as the largest `|k| * size` and the smallest `hc / size`, and on the query's distance from the profile.
- Deriving these bounds, and from them the box widening and the pruning test actually emitted, is the mandatory first deliverable of A, reviewed before the shader change is merged. This document does not supply the derivation and does not offer a shortcut formula for it.
- The bound has a supported domain per query, not only per profile: a maximum distance of the query from the profile box, and ranges of curvature and segment length. A query outside the domain takes the full loop. A profile for which no bound can be established gets `nodeCount = 0`, and `nodeCount = 0` means the full loop everywhere, as today.
- The PoC pruned with `cur (1 + 4e-5) + tieAbs` against boxes rounded to nearest float32 and not widened. That produced no differing value in the lattice check of section 2.3. It is a starting point, not a proof, and the lattice check must not be cited as one.

### 3.2 Data

Per profile, appended after the list texels:

- Hierarchy nodes in depth-first preorder, two texels each:
  - texel 0: `(minX, minY, maxX, maxY)`
  - texel 1: `(skip, count, i0, i1)`. `skip` is the index of the next node after this node's subtree. `count` is 0 for an inner node, else 1 or 2, and `i0`, `i1` are segment indices.
- The cell texel, currently `(start, count, 0, 0)`, becomes `(start, count, seed, 0)`, where `seed` is the index of the cell's candidate nearest to the cell centre.

Uniform rows are unchanged in number. Row `l`, currently `(listBase, tieAbs, 0, 0)`, becomes `(listBase, tieAbs, nodeBase, nodeCount)`, which leaves it full. Per-profile pruning data (the constants of the pruning test and the domain radius of section 3.1) go in one header texel at `nodeBase`; nodes start at `nodeBase + 1`.

`TexelCount`, the atlas budget and `MaxTexels` account for `1 + 2 * nodeCount` more texels, using the actual node count (at most `2 N - 1` for N segments). Reserve the hierarchy texels before computing the list budget. If the hierarchy does not fit, write `nodeCount = 0` (full loop, as today) and keep the grid: A must not make a profile that 0.3.0 supports fail or lose its grid. All indices stay below 2^24.

### 3.3 Builder (`ProfileField`)

- Box of a segment: endpoints, plus the axis extrema of an arc (the existing `Extend` logic).
- Build top-down. At each node, split the segment set at the median of the box centres along the longer axis of the centre bounds. Stop at two segments or fewer.
- Emit in preorder and fill `skip` after each subtree.
- Boxes written to the texture must contain the float32-encoded segment: round each bound outward to float32 and then widen by the amount derived in section 3.1.
- The CPU evaluator keeps its own double boxes with its own widening.
- Build cost is paid once per profile hash, like the grid. Sorting at every level is O(N log^2 N), which is acceptable here; median selection gives O(N log N) if it is ever needed.

### 3.4 Shader (`FrepShaderGen.ExtrudeLib`)

Replace the `else` branch of `sdProfile` (the loop over `g.w`) by a seeded traversal. The in-grid branch is unchanged.

```glsl
void profileFar(vec2 p, int segBase, int nodeBase, int nodeCount, float seed, float tieAbs, float slack, inout float pos, inout float neg)
{
    profileSeg(p, segBase + 2 * int(seed), pos, neg);
    int i = 0;
    for (int it = 0; it < nodeCount; it++)
    {
        if (i >= nodeCount) break;
        vec4 a = sceneTexel(nodeBase + 1 + 2 * i), b = sceneTexel(nodeBase + 2 + 2 * i);
        vec2 e = max(max(a.xy - p, p - a.zw), 0.0);
        if (dot(e, e) > min(pos, neg) * slack + tieAbs) { i = int(b.x); continue; }
        if (b.y > 0.0)
        {
            profileSeg(p, segBase + 2 * int(b.z), pos, neg);
            if (b.y > 1.0) profileSeg(p, segBase + 2 * int(b.w), pos, neg);
            i = int(b.x);
        }
        else i++;
    }
}
```

The listing shows the traversal only. The skip test `dot(e, e) > min(pos, neg) * slack + tieAbs` stands for the test derived in section 3.1, with its constants read from the header texel. In `sdProfile`, for a point outside the grid: if `nodeCount` is 0, or the point is outside the supported domain, run the existing loop; otherwise clamp the cell coordinate to `[0, n.xy - 1]`, fetch that border cell, and call `profileFar` with its `seed`. The seed gives the traversal a finite running minimum before the first box test; without it the first subtree is walked in full.

Notes for the translation path:

- The loop bound is `nodeCount`, a uniform, like the existing list loops. Each iteration advances `i` by at least one, so the loop ends.
- No arrays, no recursion, only `texelFetch`. The construct is the same family as the loops already compiled for D3D11, Metal and OpenGL 4.1.
- `profileInside` (the parity fallback on ties) is unchanged. It remains a full loop and remains rare; the measured evaluation counts include it.

### 3.5 CPU (`ProfileField.Distance`)

The same traversal in doubles replaces the `else` loop, with the CPU tie constants `TieRelative` and `TieAbsolute * Cell * Cell` and the CPU pruning test from section 3.1. This also removes the full loop from the dual-contour mesher for cells outside the padded box.

### 3.6 Budget fallback

Today, when lists exceed the texel budget, the grid halves its resolution down to one cell, which is a full loop inside the grid as well. Leave that path as it is. With B, lists are short enough that it should not trigger on ordinary profiles; if it does on a fixture, report it instead of extending A.

## 4. Change B: certified biarc fitting

### 4.1 Contract

- Applies in `ExtrudeBuilder.AddPiece` to Bezier spans that are neither linear nor an arc within `exact`. Native lines, arcs and polylines are handled as today.
- Output: `ProfileSeg` arcs and lines, each arc sweep at most `pi / 2`.
- Every emitted piece carries a certified two-sided (Hausdorff) bound against the part of the source span it replaces. The certificate is run on the final stored segment, after any snapping. The bound is charged to the conversion share exactly where the chord bound is charged today (`ChordShare`, 0.7 tol), and the combined bound and the `bound > tol` failure in `Build` are unchanged.
- A piece whose certificate is inconclusive is subdivided. At the depth limit, or without a usable tangent, the piece falls back to today's certified `Flatten`.
- If `CheckTopology` fails on a fitted profile, or fitting exhausts its work or segment budget, the whole profile is converted again with chords only (the 0.3.0 path) before any failure is reported. With that retry, the fit does not fail where 0.3.0 succeeds.
- A fitted piecewise-arc boundary generally provides G1 rather than G2 continuity: unequal signed curvatures jump at joins, so reflection lines and zebra stripes can show kinks absent from the source. Positional tolerance does not bound curvature error. Curvature analysis describes the fitted wall; it is not a guarantee about the source wall. Joints between accepted arcs are tangent-continuous up to a bounded angular residual, which the builder computes from the stored segments and reports as a maximum. Source corners stay corners. Joints at fallback chords are facets; the command reports how many pieces fell back.

### 4.2 Fitting a piece

Input: a Bezier piece with control points `b0 .. bn` (homogeneous, positive weights) in profile-plane coordinates.

1. End tangents `t0`, `t1`: the normalized first and last control-polygon legs. If an end leg is shorter than `1e-9` times the piece's control-polygon length, do not skip to the next leg: fall back to chords for this piece.
2. Biarc with equal tangent lengths. With `v = p1 - p0` and `t = t0 + t1`:
   with `a = 2 (1 - t0.t1)`, `b = v.t`, `c = v.v`, solve `a d^2 + 2 b d - c = 0`. For `a > 0`, use `d = c / (b + sqrt(b^2 + a c))` when `b >= 0`, and `d = (sqrt(b^2 + a c) - b) / a` when `b < 0`, avoiding cancellation in either case. For `a = 0`, require `b > 0` and use `d = c / (2 b)`; otherwise reject. Guard the coefficient calculation and reject non-finite or unresolved degenerate inputs. Anti-parallel tangents are not excluded by the root formula alone; the sweep and geometry checks still apply.
   Junction `J = (p0 + d t0 + p1 - d t1) / 2`. Arc 1 runs from `p0` to `J` with start tangent `t0`; arc 2 from `J` to `p1` with end tangent `t1`.
3. Convert each arc to `ProfileSeg(A, B, bulge)` with `bulge = tan(alpha / 2)`, where `alpha` is the signed angle from the start tangent to the chord `B - A`. Keep near-flat arcs as arcs: the curvature form in `ProfileField.Encode` is stable for them. Only a bulge below `1e-9` in magnitude is stored as 0.
4. Reject the candidate (and subdivide) if `d <= 0`, anything is non-finite, either sweep exceeds `pi / 2`, or either chord is shorter than `exact`.
5. Certify (4.3). On success emit; otherwise split the piece at parameter 1/2 with de Casteljau and recurse, to a depth limit of 24.

Use the same `Point2d` for `J` and for split points on both sides, so the existing endpoint snap in `ToSegments` moves nothing inside a fitted span. Use the same tangent vector on both sides of a split point. The tangent a stored arc actually has at its end is reconstructed from `(A, B, bulge)` and can differ from the input tangent by rounding; that difference is the angular residual of 4.1.

### 4.3 Certificate

The certificate works on the stored segment in the form the evaluator uses, not on a centre and radius. From `(A, B, bulge)` derive, as `ProfileField.Encode` does, the midpoint `M`, the unit tangent `T` at `M`, the left normal `N`, the signed curvature `k`, the half chord `hc` and the endpoint height `ye`. A line is the case `k = 0`, and everything below covers it without a separate path.

Coordinates. Before forming any polynomial, translate the control points so that `M` is the origin, rotate to `(T, N)`, scale by `1 / hc`, and scale the weights so the largest is 1. The quantities below are dimensionless; unresolved conditioning still causes subdivision or fallback. The mathematical certificate is invariant under a common scaling of the homogeneous weights. Scale `k` and the bound `delta` accordingly.

For a source point with local coordinates `(x, y)`, the evaluator's radial quantity is `st = k (x^2 + y^2) - 2 y`, and the signed distance `s` to the full circle or line satisfies `st = s (2 + k s)`. Hence, with `q = |k| delta < 1`:

```
|s| <= delta   if and only if   -delta (2 - q) <= sigma * st <= delta (2 + q),   sigma = sign(k), or 1 when k = 0
```

Pairing. Use the construction's normal at `J` to choose a split parameter `ts` near its crossing with the source (a few bisection steps on the sign of the side function; it need not be a root). Sub-piece 1 is `[0, ts]` and is paired with segment 1; sub-piece 2 is `[ts, 1]` and is paired with segment 2. Each sub-piece is obtained by de Casteljau. Certification uses each final stored segment's own endpoint normals: the two stored tangents at `J` need not agree exactly after rounding or line replacement.

For each pair, with sub-piece `C = (X, Y) / W` in the segment's local coordinates:

1. **Radial.** Form in Bernstein basis, degree 2n:
   `hU = sigma (k (X^2 + Y^2) - 2 Y W) - delta (2 + q) W^2` and `hL = sigma (k (X^2 + Y^2) - 2 Y W) + delta (2 - q) W^2`.
   All coefficients of `hU` at most 0 and all coefficients of `hL` at least 0 imply `|s| <= delta` on the whole sub-piece.
2. **Branch.** Every control point satisfies `W - k Y >= W / 2`. By the hull property the whole sub-piece lies in the half-plane `1 - k y >= 1/2`, the side of the centre that contains the stored arc (sweep at most `pi / 2`). This selects the near branch of the circle and the correct ray of each bounding normal; for a line it holds trivially.
3. **Angular excursion.** The segment's wedge is bounded by the normal lines at its two endpoints (for a line, the two perpendiculars; for an arc, the rays from the centre through the endpoints). Define `eta` as the largest of:
   - the largest distance by which a control point of the sub-piece lies on the wrong side of either bounding line, divided by its weight (0 if none does);
   - the absolute distances from both sub-piece endpoints to their corresponding stored-segment endpoint normal lines, using the start-to-start and end-to-end pairing.
   All distances use normalized line normals and the positive rational weights. The first term bounds how far any source point leaves the wedge. The endpoint terms bound how far short of either end the sub-piece stops; without them a sub-piece could end well inside its wedge with no excursion at all. They also cover endpoint movement from snapping and normalization error, even when it points into the wedge.
4. **Forward distance.** A source point inside the wedge is within `delta` of the segment. A source point outside the wedge is within `eta` of a bounding line, on the branch of step 2 and radially within `delta`; its distance to the segment's end point is at most `delta + 2 eta / (1 - q)` (the chord from its radial foot to the end point is at most `2 eta / (1 - q)`, since the foot's perpendicular distance to the bounding ray is at most `eta r / (r - delta)`).
5. **Coverage.** Each sub-piece is continuous, radially within `delta`, on the branch of step 2, and its paired endpoints lie within `eta` of their corresponding endpoint normals. By the intermediate value theorem its angular coordinate (or its along-line coordinate when `k = 0`) covers the segment except possibly end slivers. Each sliver has chord length at most `2 eta / (1 - q)`. Every point of the stored segment therefore has a source point within `delta + 2 eta / (1 - q)`.

For the chord bound in steps 4 and 5, put `r = 1 / |k|` for the proof only. The radial test gives `rho <= r + delta <= 1.5 r`, and the branch test gives the radial direction a cosine of at least `1/3` toward the arc midpoint. Stored endpoint directions are at most `pi / 4` from that direction. Thus their angular separation is below `acos(1/3) + pi/4 < 2 pi/3`, where chord length `2r sin(theta/2)` is at most twice the perpendicular distance `r |sin(theta)|`. Radial projection multiplies the source's normal-line distance by at most `r / (r - delta) = 1 / (1 - q)`. This establishes the stated factor of two without an arc-length approximation. For a line, endpoint distance is bounded directly by the radial and along-line excursions.

The certified Hausdorff bound for the pair is `delta + 2 eta / (1 - q)` in both directions, with `q <= 1/2`, and the piece's bound is the larger of its two pairs. It is this final bound, not `delta`, that must fit the conversion share. If `eta` is large, move `ts` by bisection and retry once, then subdivide.

Choose `delta` by a short geometric search (for example starting at half the conversion share and halving up to three times) and keep the smallest for which both pairs pass and the final bound fits. If none does, the piece is subdivided.

Rounding. Sign decisions on coefficients must be safe against rounding in double precision. Either evaluate with outward rounding, or carry a derived forward-error bound for every coefficient and accept `coefficient <= -err` or `coefficient >= err`. This analysis includes construction of the coordinate frame and curvature from the final stored segment, normalization, de Casteljau subdivision, polynomial products, endpoint-normal distances, and conversion of the final bound back to profile units. The excursion `eta` is increased by its own error bound. An inconclusive sign is a failure of the candidate, never an acceptance: subdivide or fall back to chords.

Status. This is the circle-residual certificate of the research document, section "Certified arcs and biarcs", made concrete in the evaluator's own variables. It has not been implemented; the PoC used samples. The first deliverable of B is this certificate with the fixtures of section 6, reviewed before the fitter is wired into the command.

### 4.4 What stays as it is

- `CheckTopology` runs on the converted loops and already handles arcs.
- Corner flags, the tie rule and the parity fallback are unchanged; fitted joints turn by far less than the 60-degree flag threshold and carry no flag.
- `ExtrudeProfile` format, hash, persistence keys and the carrier Brep code are unchanged. The carrier gets one cylindrical side face per arc where it had one planar face per chord.
- The command's `Tolerance` option keeps its meaning.

### 4.5 Existing objects

The canonical profile is persisted, so objects created with 0.3.0 keep their chords. They get A. They do not get B unless re-created from their source curves. Do not refit silently on load: it would change stored geometry. A "refit" action is a separate decision (section 8).

## 5. Out of scope

- Other curve primitives and source-curve evaluation in the shader. Neither is measured here. For a non-rational quadratic Bezier, the stationary-distance equation `(C(t) - p) dot C'(t) = 0` is cubic; the nearest point is selected from all valid stationary roots and the endpoints. Polynomial quadratics do not represent circular arcs exactly. Similar asymptotic approximation orders do not establish equal segment counts or GPU cost; rational quadratics are a separate option and can represent arcs exactly. Another option is a hybrid that splits the source into pieces and refines distance candidates, using safeguarded root finding or subdivision with bounds. This can retain the source's curvature where the source is regular and sufficiently smooth, within a controlled numerical error. It requires a certified global candidate set and bounds covering every competing minimum; proving a unique projection on a piece is one possible simplification, not a universal requirement. A certified lower distance bound can support safe ray steps before complete convergence, but it must not replace the modeling value fed to offset/CSG without the separate value/error contract. Whether these methods beat 5 to 8 arc candidates per cell is an open question for a separate experiment after A and B using the same benchmark page. Source-curvature fidelity, if required, would justify revisiting that order before B.
- Conservative bounds outside the grid, narrow bands, early exits, direction-aware steps (plan section 7). They change values away from the surface.
- Hierarchy traversal inside the grid, ordered traversal, greedy fitting (section 2.4).
- Tightening the chord fallback. With B it only handles degenerate pieces.
- Building the carrier Brep from the source curves to reduce face count further.

## 6. Acceptance

### 6.1 Exactness (A)

- The numerical bound of section 3.1 is written down with its supported domain, and profiles outside it take the full loop.
- CPU: on each fixture, `ProfileField.Distance` with the hierarchy equals the full-loop result exactly (`==` on doubles) at no fewer than 100,000 points, of which at least half lie outside the grid, including points on grid borders and at distances up to 100 times the profile size.
- GPU: the float32 port already used for the 0.3.0 review reports zero differing values between the hierarchy path and the full loop on the same points.
- These equality checks are tests of the bound, not a substitute for it.
- Signs and values on the 0.3.0 numeric fixtures (spike, notch, tiny holes, 2000:1 aspect, 2000-gon, touching squares) are unchanged.

### 6.2 Fitting (B)

- For every fixture and tolerance in {1e-4, 1e-5, 1e-6} of the size: a dense independent check (at least 1000 samples per source span, both directions) finds no deviation above the reported bound, and the reported bound is at most the conversion share.
- Fixtures include: periodic cubic B-splines (the three above), an ellipse and another rational span, a curve with inflections, a curve with a cusp or zero-length end leg (must fall back, not fail), a degree-5 or higher span, a curve with a sharp corner between smooth spans (the corner survives), and a profile with a narrow gap near the tolerance (topology check still decides).
- Target: segment count at 1e-5 at most one third of the 0.3.0 chord count on the three B-spline fixtures. (The sampled bisection fit reached 17%, 26% and 25%.) This and the B timing lines of 6.3 are targets subject to the certificate; if the certified fitter misses them, report the counts and stop before tuning.
- The reported angular residual at accepted arc joints is below 1e-6 radians on the fixtures, fallback pieces are counted in the command output, and zebra shading on a fitted profile shows no facets away from reported fallback pieces.
- A profile on which the fitted result fails `CheckTopology` is converted with chords and succeeds if 0.3.0 succeeds.

### 6.3 Performance, on the plugin

Measure in Rhino 9 on D3D11 with `TestMaxSpeed` in a maximized perspective viewport, same camera, same machine, 0.3.0 against the candidate. Report milliseconds per frame.

- Scenes: each B-spline fixture at document tolerance 1e-5 of its size, (a) alone, (b) with one FSphere two profile-sizes away, (c) blended with that sphere by a smooth union.
- A alone, on a 0.3.0-created object: scene (b) at least 4 times faster for profiles of 1000 or more segments.
- A + B, object re-created: scene (a) at least 5 times faster and scene (b) at least 10 times faster than 0.3.0.
- No scene gets slower by more than 5%, including a profile of 12 native lines and arcs.
- Shader compile time for a scene with an extrusion does not grow by more than 20% on any backend, and the shader still compiles through SPIRV-Cross to HLSL, MSL and GLSL 4.1.
- `FExtrude` on the 60+24 control-point fixture at 1e-5 completes in under one second including fitting, grid and hierarchy.

If a plugin number contradicts section 2 (for example A gives little in scene (b)), stop and report before continuing: it would mean the cost is somewhere this analysis did not look.

### 6.4 Additional review gates

- Instrumented counts, reported separately and not folded into one weighted number: segment evaluations per march step, hierarchy node visits per step, and the fraction of `sdProfile` calls that reach `profileInside`.
- Targeted points for 6.1: ties, points within 1e-6 of the size from the boundary, grid-cell seams, the grid border, and points on node box faces.
- Certificate fixtures for 6.2 additionally: rational spans whose weights span several orders of magnitude; the same curve with all homogeneous weights rescaled (the verdict and the bound must not change); mixed line/arc biarcs; near-flat arcs.
- Dense two-direction sampling is an independent check of the certificate, never the certificate.
- Value-level comparison of the field, candidate against 0.3.0 on the same stored profile, under offset, intersection, difference and smooth union with another primitive: equal for A.
- Timing protocol: state the viewport pixel size, discard a warm-up run, repeat at least three times and report the median.

### 6.5 Not covered by these gates

Metal and OpenGL runtime, Rhino 8, integrated GPUs. State them as untested unless they are run.

## 7. Order of work

1. A: builder, texture layout, shader, CPU evaluator. Gates 6.1 and the A line of 6.3.
2. B: certificate with its fixtures first, then the fitter, then the command path. Gates 6.2 and 6.3.
3. Re-measure the list statistics and the budget fallback with fitted profiles, and report anything that still exceeds 5 ms at 4K in scene (b).

## 8. Open decisions

1. **Existing chord objects.** Leave them (recommended for this change), or add an explicit "refit from source curves" action in the inspector. Never automatic.
2. **Sweep limit per fitted arc.** `pi / 2` keeps the wedge convex and `q` small. A larger limit saves few segments on free-form curves; recommended to keep `pi / 2`.
3. **Greedy fitting.** Up to 28% fewer arcs for a slower, still one-off, fit. Recommended as a follow-up only if 6.3 falls short.

## 9. Reproducing the measurements

From `docs/research/extrude/gpu/`, with Node 22, Chrome and Git Bash on Windows:

```
node perf/counts.mjs
bash perf/run.sh perf_4k.json "tol=1e-4,1e-5&w=3840&h=2160" 560
bash perf/run.sh perf_lmax.json "p=blob12,ring60&tol=1e-5&lmax=96&w=3840&h=2160" 300
```

`perf/curves.mjs` holds the test curves, the reproduction of the shipped flattening, the biarc fitters and the hierarchy builder and packer. `perf/perf.html` holds the shader port and the five variants (`shipped`, `bvhOut` = A, `bvhAll`, `ordOut`, `ordAll`). In the tables above, "A only" is `bvhOut` on the shipped chords, "B only" is `shipped` on the greedy biarc profile, and "A + B" is `bvhOut` on the greedy biarc profile. Results: `perf/counts_results.json`, `perf/perf_4k.json`, `perf/perf_lmax.json`.
