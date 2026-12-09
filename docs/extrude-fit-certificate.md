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
- Binomial coefficients are computed in exact 64-bit integer arithmetic. The certificate refuses degrees above `MaxDegree = 24`, so every coefficient up to `C(48, 24) = 3.2e13` is below `2^53` and exact as a double. Each binomial enters the products as its own exact interval, and the products and the division by `C(2n, k)` are interval operations. `FitSpan` raises the budget exception for a span above degree 24, which sends the whole profile to the 0.3.0 chord path.

So every sign test is applied to an interval that contains the exact coefficient. A test passes only if the whole interval is on the safe side. A coefficient that straddles 0 is inconclusive and fails the candidate, which then subdivides or falls back to chords; it is never accepted.

The sub-piece is obtained by de Casteljau on intervals at a parameter `s`. `s` is an exact double, and `1 - s` is formed as the interval `[1] - [s]`, so no exactness assumption on `s` is needed. The interval control points enclose the exact sub-curve's control points, and the sub-pieces share their split parameters, so together they cover the source span exactly.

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

The fallback is a per-piece line conversion certified the same way. Each candidate is the line between the stored endpoints, certified by `Certify` with bulge 0 (`k = 0`, `sigma = 1`) on the piece's interval control points. The same `delta` grid is used. If no value passes, the piece is halved, to depth 24. So the fallback also charges the interval widths and proves two-sided coverage, through the line case of section 4.

The fallback is used:

- when an end leg is shorter than `1e-9` of the control-polygon length;
- when a split point has no usable tangent;
- at the fitting depth limit.

If the fallback itself reaches depth 0, the budget exception sends the whole profile to the 0.3.0 chord path.

## 5. Integration

The fitter receives the stored start and end points of each span. It reuses the same `(double, double)` for `J`, for every split point, and between consecutive spans, so the segments it emits are already joined end to end. `ExtrudeBuilder` passes the previous stored point as each span's start, and the loop's first point as the last span's end.

A fitted segment whose endpoint is still moved by the existing snap is certified again against its own sub-piece after the snap. That happens at a joint with a native line, arc or polyline whose endpoint differs in the last bits.

Any of these sends the whole profile, every loop with fresh counters, back through the 0.3.0 chord conversion:

- a re-certification fails;
- the converted profile fails the topology check or the tolerance bound;
- the fit exceeds its budget. There is one counter for the whole profile, covering 200,000 emitted segments (fitted, fallback and native alike) and 4,000,000 certificate evaluations.

The command then says that arc fitting was not used, and why.

**Smooth joins and the reported residual.** A join is expected to be smooth when the source tangents on both sides of it agree within `1e-9` rad. The source tangents are taken from:

- the first and last control-polygon legs of a fitted span;
- the end-leg directions of a native line or polyline;
- `TangentAtStart` and `TangentAtEnd` of a native arc.

This covers joins inside a span (`J` and split points), between spans, between a fitted span and a native piece, and the loop's wrap. A join at which either segment is a fallback line is a facet and is not counted. A join whose source tangents differ is a corner, is never counted, and stays a corner in the output. The reported residual is the largest angle between the stored end tangent and the next stored start tangent over the expected smooth joins. The command prints it, along with the number of pieces that fell back to lines.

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
- a rational span whose weights run from 1e-3 to 1e3, and the same span with every weight multiplied by 1e6 and by 1e-6;
- a cubic within 1e-7 of a line, and a near-flat circular arc;
- a line span followed by a quarter-circle span;
- a degree-24 span, the largest degree the certificate accepts;
- two cubic spans meeting at a sharp corner.

Each runs at tolerances 1e-4, 1e-5 and 1e-6 of its size, with every loop closed and its joints, the wrap included, marked as the builder marks them. The independent check:

- takes 2001 samples per source span, measuring exact distance to the arcs and lines;
- takes 201 samples per stored segment, measuring distance to the source by 4000 samples plus 80 ternary-search refinements;
- requires the sampled deviation to be at most the reported bound, and the bound at most the share.

The chord column is a replica of the 0.3.0 `Flatten` on the same spans and tolerance.

Results (51 rows, all OK):

- **Bounds.** No sampled deviation exceeds the reported bound. The largest ratio is 0.972 (degree 24 at 1e-6); the free-form profiles sit at 0.73 to 0.86. Every bound is within the share.
- **Weight rescaling.** The three weight fixtures give identical segment counts and verdicts. Their bounds agree to a relative 1.7e-10, not bit for bit: the interval widths depend on the scale of the weights.
- **Fallbacks.** The cusp and the zero-length end leg fall back to certified lines (1 fallback each) and succeed.
- **Corner.** The corner joint is not marked smooth.
- **Joint residual.** At smooth joints, the wrap included, the residual is at most `1.5e-12` rad, against a target of `1e-6`.
- **Segment counts at 1e-5 against the chord path on the same spans:**

| Profile | Arcs | Chords | Ratio |
|---|---:|---:|---:|
| blob12 | 236 | 990 | 0.238 |
| blob40 | 628 | 1888 | 0.333 |
| ring60 | 994 | 2540 | 0.391 |
| ellipse | 176 | 1024 | 0.172 |

The 6.2 target, at most one third, is met by blob12 and the ellipse, met at the limit by blob40, and missed by ring60.

Three kinds of span come out with more segments than the chord path:

- the line fallback: 1.2 to 1.7 times the chords on the cusp and the zero-length end leg, because a certified line must stay within `share / 2` while `Flatten` uses the whole tolerance;
- extreme weights at the coarsest tolerance: 1.18 times at 1e-4, falling to 0.45 at 1e-6;
- near-lines: two segments against one chord, since every biarc has two.

Spec 6.2 says to report a miss and stop before tuning, so these are the counts of the certificate exactly as specified. The largest accepted bound is always half the share, because `delta` never exceeds `share / 2`. Raising that cap (towards `0.9 share`) or a greedy fit (spec 8.3) are the tuning options. Either is a separate decision.

## 7. In Rhino

`docs/research/extrude/fit/native_check.py` runs `FExtrude` in a scripted Rhino 9 and records the command line, the stored profile, and the time of the command itself (shader compile excluded). `run_native.ps1 -Label <name> -Yak <package>` installs a package and runs it. The B build (`0.3.1-fit.1`: these sources with the 0.3.0 shader library) and 0.3.0 were run on the same machine. Results are in `docs/research/extrude/fit/native/`.

| Case | Tol | 0.3.0 segments | B segments | 0.3.0 ms | B ms | B path |
|---|---:|---:|---:|---:|---:|---|
| blob12 | 2e-5 | 1006 | 240 | 498 | 247 | arcs |
| blob40 | 2e-5 | 1928 | 642 | 860 | 1039 | arcs |
| ring60 | 2e-5 | 2559 | 998 | 2591 | 1621 | arcs |
| ellipse | 4e-5 | 1024 | 176 | 166 | 150 | arcs |
| two Béziers with corners | 2e-5 | 512 | 68 | 256 | 132 | arcs, corners kept |
| zero-length end leg | 2e-5 | 590 | 421 | 268 | 614 | 1 piece as certified lines |
| degree 25 | 2e-5 | 844 | 844 | 401 | 646 | whole-profile chord retry |
| hole 0.3 tol from the boundary | 2e-5 | fails | fails | 21 | 21 | same message |
| hole 0.6 tol from the boundary | 2e-5 | fails | fails | 16 | 16 | same message |
| hole 1.2 tol from the boundary | 2e-5 | 1009 | 243 | 575 | 254 | arcs |
| hole 3 tol from the boundary | 2e-5 | 1009 | 243 | 609 | 239 | arcs |

- Every case succeeds or fails exactly as in 0.3.0.
- The degree-25 curve goes through the whole-profile retry and ends with the 0.3.0 chords.
- The command reports the line pieces, the retry, and the largest tangent mismatch, which is at most `1.5e-13` rad.
- The command is under one second except on blob40 (1.04 s) and ring60 (1.62 s, against 2.59 s for 0.3.0).
- `hourglass.py` (construction by Sol) makes the fitted profile fail `CheckTopology` while the chords pass. A convex cubic is mirrored across its tangent line where its fit overshoots outward, offset by 0.3–0.525 tol, and closed into one loop. The two fitted sides overshoot into the neck and cross; the chords retreat from it. In all six cases B reports "arc fitting was not used (the converted curve crosses itself …)" and stores the same 1026 chords, with the same bound, as 0.3.0. The sweeps `topo_sweep.py` and `neck_sweep.py` did not reach this branch: their gaps either fail in the region step before fitting, as in 0.3.0, or leave the fit room.
- A zebra capture of blob40, in a union with a far sphere so that FZebra stripes it, shows no visible difference from 0.3.0 at this view: the chord facets are below the stripe detail there.

### Frame time

`docs/research/extrude/bvh/native/run_native.ps1` with the B build, same harness, viewport (1600×900), GPU and scenes as the A measurements. Tolerance is `1e-5` of the size. The table shows the median ms per frame of 3 timed TestMaxSpeed runs after a warm-up. 0.3.0 is the `v030_2` run.

| Scene | 0.3.0 segments | B segments | 0.3.0 | B | B / 0.3.0 |
|---|---:|---:|---:|---:|---:|
| blob12 a | 990 | 236 | 280 | 68 | 0.24 |
| blob12 b | | | 232 | 58 | 0.25 |
| blob12 c | | | 206 | 53 | 0.26 |
| blob40 a | 1888 | 628 | 550 | 220 | 0.40 |
| blob40 b | | | 380 | 155 | 0.41 |
| blob40 c | | | 337 | 128 | 0.38 |
| ring60 a | 2540 | 994 | 963 | 388 | 0.40 |
| ring60 b | | | 578 | 249 | 0.43 |
| ring60 c | | | 481 | 195 | 0.41 |
| native12 a | 19 | 19 | 6.0 | 5.8 | 0.96 |
| native12 b | | | 3.6 | 3.8 | 1.06 |
| native12 c | | | 3.2 | 3.5 | 1.11 |

Scene a is the extrusion alone, b adds a sphere beside it, and c is the smooth union of the two.

These timings predate the primitive-order fix described in [extrude-hierarchy-outcome.md](extrude-hierarchy-outcome.md). Scenes b and c may compare different primitive orders and generated programs across runs. The single-object a scenes avoid that confounder and show about 2.5 to 4.1 times faster rendering for the free-form fixtures.

- Free-form profiles render 2.3 to 4.2 times faster.
- The cell lists shrink with the segment counts: the longest list is 43 / 52 / 72 against 235 / 171 / 122.
- native12 is unchanged: its profile and shader library are the same as 0.3.0. Its spread (−4% to +11%) is within the two 0.3.0 runs' noise: the a6224ac rerun of native12 c is 3.6.

## 8. Not covered here

- The A shader (the hierarchy outside the grid) is not part of this build: it was slower in Rhino than the shader it replaces. The native investigation is in [extrude-hierarchy-outcome.md](extrude-hierarchy-outcome.md).
