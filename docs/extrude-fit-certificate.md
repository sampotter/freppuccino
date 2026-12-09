# FExtrude biarc fitting: the certificate as implemented

This note covers the first deliverable of change B (spec 4.3): the certificate, its rounding argument, and the fixtures. The fitter is in the same file, `src/Freppuccino/Extrude/ArcFit.cs`, but is not yet wired into `ExtrudeBuilder`.

## 1. What is certified

`ArcFit.Certify(piece, seg, delta)` takes:

- a source sub-piece: a rational Bezier curve in profile coordinates, given as homogeneous control points whose coordinates are intervals (`HPoint`, `Iv`);
- a stored segment `seg = (A, B, bulge)`, which are the doubles that will be written to `ExtrudeProfile`;
- a radial tolerance `delta`, normalized by the half chord.

It returns either NaN (not certified) or an upper bound `E`, in profile units, on the two-sided Hausdorff distance between the exact curve the intervals enclose and the exact segment `(A, B, bulge)`. The exact segment is the arc through `A` and `B` with bulge `tan(sweep / 4)`, or the line when the bulge is 0. That is the segment `ProfileField.Encode` encodes and the carrier Brep draws. The evaluator's own float error is covered separately, by the A bound and the existing evaluator analysis.

## 2. Everything from the stored segment is rational

The spec derives the frame from `Encode`, which uses `atan`, `sin` and `sqrt`. The certificate uses the exact rational forms of the same quantities instead, so no library call needs an error bound:

| Quantity | Exact form, with `D = B - A`, `L2 = |D|^2`, `b = bulge` |
|---|---|
| midpoint `M` | `(A + B) / 2 + (b / 2) (D.y, -D.x)` |
| normalized local coordinates of a point `P` | `x = 2 (P - M).D / L2`, `y = 2 (P - M).D_perp / L2`, `D_perp = (-D.y, D.x)` |
| normalized curvature `k hc` | `2 b / (1 + b^2)` |
| endpoints | `A = (-1, b)`, `B = (1, b)` |
| end tangents | `t_A = (c, -s)`, `t_B = (c, s)`, `c = (1 - b^2) / (1 + b^2)`, `s = 2 b / (1 + b^2)` |
| sweep at most `pi / 2` | `b^2 + 2 |b| - 1 <= 0` |

These are identities, not approximations:

- `sin(2 atan b) = 2b / (1 + b^2)` and `cos(2 atan b) = (1 - b^2) / (1 + b^2)`, so `|t_A| = |t_B| = 1` exactly.
- The sagitta is `b hc`.
- `tan(pi / 8)` is the positive root of `b^2 + 2b - 1`.

Homogeneous control points are transformed without dividing by the weight. The weights are scaled by a power of two at or above the largest weight. This is exact, and it is only for conditioning. The only irrational operation is `hc = sqrt(L2) / 2`. It is used once, to convert the final normalized bound back to profile units.

## 3. Rounding

Every operation in `Certify`, in the profile-plane projection `ArcFit.Project`, and in the de Casteljau subdivision `ArcFit.Split` runs on intervals `[lo, hi]`:

- `+`, `-`, `*` and `/` compute both candidate endpoints in round-to-nearest, then move the lower endpoint down and the upper endpoint up by one ulp (`Math.BitDecrement`, `Math.BitIncrement`). IEEE 754 makes each correctly rounded result within half an ulp, so the result encloses the exact value.
- `sqrt` is also correctly rounded in IEEE 754 and gets the same one-ulp widening.
- A division whose denominator interval contains 0, any NaN, and any infinity make the certificate fail.
- Binomial coefficients are integers up to `C(2n, n)`, exact in double for the degrees Rhino produces. Their ratios are computed as interval divisions.

So every sign test is applied to an interval that contains the exact coefficient. A test passes only if the whole interval is on the safe side. A coefficient that straddles 0 is inconclusive and fails the candidate, which then subdivides or falls back to chords; it is never accepted.

The sub-piece is obtained by de Casteljau on intervals at a parameter `s`, using `1 - s` and `s` as exact doubles. The pairing split and the halving are dyadic parameters in `(0, 1)`, so `1 - s` is exact. The interval control points enclose the exact sub-curve's control points, and the sub-pieces share their split parameters, so together they cover the source span exactly.

Two things are taken as the definition of the source rather than certified:

- **Profile coordinates.** `Project` computes `(P - O).X` and `(P - O).Y` in intervals, treating the frame's stored origin and axes as exact. Those are the same doubles `ProfileGeometry` uses to place the segments back in the world, so this is the coordinate system of the stored profile. The plane share (spec 3.1) separately bounds the out-of-plane part.
- **The construction.** The tangents, the biarc root, the junction `J`, the bulges (`atan2`, `tan`) and the pairing split are computed in plain doubles. Their accuracy affects only whether a candidate passes, never the bound, because the certificate is evaluated on the stored doubles.

## 4. The tests, as coded

With `X, Y, W` the normalized homogeneous control points of the sub-piece, degree `n`:

1. **Radial.** The Bernstein coefficients of `sigma (k (X^2 + Y^2) - 2 Y W) - delta (2 + q) W^2` must all be at most 0, and those of `sigma (k (X^2 + Y^2) - 2 Y W) + delta (2 - q) W^2` at least 0. Here `q = |k| delta` must be at most 1/2. The products are formed in Bernstein form of degree `2n`, with coefficient `C(n,i) C(n,j) / C(2n,i+j)` for each term.
2. **Branch.** Every control point satisfies `W / 2 - k Y >= 0`.
3. **Excursion.** `eta` is the largest of:
   - the per-control-point wrong-side distances `-((P - A).t_A)` and `-((B - P).t_B)`, divided by the weight;
   - the absolute values of the same distances at the sub-piece's first control point (start, against `A`) and last control point (end, against `B`).
4. **Bound.** `E = (delta + 2 eta / (1 - q)) hc`, with every term an interval. The upper endpoint is returned.

The two pairs of a biarc are certified with the sub-pieces `[0, ts]` and `[ts, 1]`, each against its own stored segment. `ts` comes from 52 bisection steps on the side of the normal line at `J`.

`delta` is tried at `share / 16, / 8, / 4, / 2` of the conversion share, in that order. The first value for which both pairs pass and the larger bound fits the share is kept. Otherwise the piece is halved, up to depth 24.

The fallback is a per-piece chord flattening:

- It is used when an end leg is shorter than `1e-9` of the control-polygon length, when a split point has no usable tangent, and at the depth limit.
- Its bound is the largest control-point distance to the chord between the stored endpoints, plus the larger distance between a stored endpoint and the piece's matching end control point.
- It uses doubles, like today's `Flatten`. That is the spec's "today's certified Flatten", not an interval certificate.

## 5. Shared endpoints and snapping

The fitter receives the stored start and end points of each span. It reuses the same `(double, double)` for `J`, for every split point, and between consecutive spans, so the segments it emits are already joined end to end. When it is wired in:

- `ExtrudeBuilder` passes the previous stored point as each span's start, and the loop's first point as the last span's end.
- A fitted segment whose endpoint is still moved by the existing snap (at a joint with a native line, arc or polyline whose endpoint differs in the last bits) is certified again against its own sub-piece after the snap.
- If that re-certification fails, the whole profile is converted again with chords only, as in 0.3.0. That retry also covers a failed topology check or an exhausted work or segment budget. It restarts conversion of every loop with clean counters.

## 6. Fixtures

Reproduce with `bash docs/research/extrude/fit/run.sh` (.NET 10; set `DOTNET`). The output is `docs/research/extrude/fit/results.txt`.

Fixtures:

- the three periodic cubic B-spline profiles of spec 2.2 (blob12, blob40, ring60 with its hole), from `docs/research/extrude/bvh/native/profiles.json`;
- an ellipse made of four rational quadratic spans;
- a rational cubic with weights 1, 3, 0.5, 1;
- a cubic with an inflection;
- a cubic with a zero-length end leg;
- a cubic with a cusp;
- a degree-6 rational span;
- two cubic spans meeting at a sharp corner.

Each runs at tolerances 1e-4, 1e-5 and 1e-6 of its size. The independent check:

- takes 2001 samples per source span, measuring exact distance to the arcs and lines;
- takes 201 samples per stored segment, measuring distance to the source by 4000 samples plus 80 ternary-search refinements;
- requires the sampled deviation to be at most the reported bound, and the bound at most the share.

Results:

- **Bounds.** No sampled deviation exceeds the reported bound: the sampled deviation is 0.55 to 0.90 of the bound. Every bound is within the share.
- **Fallbacks.** The cusp and the zero-length end leg fall back to chords (1 fallback each) and succeed.
- **Corner.** The corner survives: the corner joint is not marked smooth.
- **Joint residual.** At smooth joints the residual is at most `5e-13` rad, against a target of `1e-6`.
- **Segment counts at 1e-5 against the chord fallback on the same spans:**

| Profile | Arcs | Chords | Ratio |
|---|---:|---:|---:|
| blob12 | 236 | 990 | 0.238 |
| blob40 | 628 | 1888 | 0.333 |
| ring60 | 994 | 2540 | 0.391 |

The 6.2 target, at most one third, is met by blob12, met at the limit by blob40, and missed by ring60.

Spec 6.2 says to report a miss and stop before tuning, so these are the counts of the certificate exactly as specified. The largest accepted bound is always half the share, because `delta` never exceeds `share / 2`. Raising that cap (towards `0.9 share`) or a greedy fit (spec 8.3) are the tuning options. Either is a separate decision.

## 7. Not covered here

- Wiring into `ExtrudeBuilder`, the whole-profile chord retry, the command's fallback and residual report, and the `CheckTopology` fixture with a narrow gap. These need Rhino, and come with the fitter step.
- The cost of the fit in the command. Per profile it is a few milliseconds to tens of milliseconds here, in a harness that also runs the dense check.
