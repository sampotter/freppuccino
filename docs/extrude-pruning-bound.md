# FExtrude hierarchy: numerical pruning bound

Date: 2026-12-08. First deliverable of change A in [extrude-performance-spec.md](extrude-performance-spec.md), section 3.1. It derives the skip test the traversal may use outside the grid, its constants, the per-profile conditions under which a profile gets a hierarchy at all, and the per-query domain. Everything outside them takes today's full loop.

The same derivation covers the GPU (`float`, unit roundoff `u = 2^-24`) and the CPU (`double`, `u = 2^-53`). Constants are given for both.

## 1. What must be preserved

Both evaluators compute, over a set of segments, `pos` and `neg` (minima of the computed `d2` by computed side), then

- `best = min(pos, neg)`, `sg = pos < neg ? 1 : -1`,
- tie: `fl(|fl(pos - neg)|) <= fl(fl(alpha * best) + tau)` triggers the parity fallback.

GPU: `alpha = fl32(2e-5)`, `tau = l.y = fl32(1e-12 Cell^2)`. CPU: `alpha = 1e-9`, `tau = fl(fl(1e-20 Cell) Cell)`. Initial values are the sentinel (`1e30` / `double.MaxValue`), and `v` below stands for a segment's computed `d2`.

**Lemma 1.** Let `best` be the full-loop minimum. If every skipped segment has `v > U(best)`, with

`U(b) = b (1 + alpha (1 + 4u)) + tau (1 + 4u)`,

then `best`, `sg` and the tie decision are those of the full loop, bit for bit.

Proof. The segment attaining `best` has `v = best <= U(best)`, so it is evaluated and the minimum is unchanged. Only the minimum of the other side can change, from `o` to some `o' >= o`, and then `o = v > U(best)` for a skipped segment. `pos < neg` is unchanged because both `o` and `o'` exceed `best`. The tie predicate is monotone in the other side's value, since `fl` is monotone and `|best - o| = o - best`. It is false at `o`: `fl(o - best) >= (o - best)(1 - u) > (alpha best (1 + u) + tau)(1 + u) >= fl(fl(alpha best) + tau)`, and the middle inequality follows from `o > U(best)` for `u <= 2^-20`. This holds with or without FMA contraction of `alpha best + tau`. So the predicate is also false at `o'`. If a side has no evaluated segment, its value is the sentinel, and the same argument applies with `o' = sentinel` when the sentinel is below `o`. The domain keeps every `v` far below the sentinel (section 6). ∎

So a skipped opposite-side candidate that would have triggered parity has `v <= U(best)` and is never skipped. The traversal holds the running minimum `cur >= best`, and `U` is increasing, so it is enough to skip a node only when a lower bound on every `v` in it exceeds `U(cur)`.

Lemma 1 compares values that the two paths compute for the same segment, so both paths must compute `profileSeg` identically. On the CPU, `SegDist2` is one method, and .NET neither contracts nor reassociates. On the GPU, the far branch has a single `profileSeg` call site, shared by the full loop and the traversal, and its arithmetic is marked `precise` (section 7).

## 2. Reference geometry of a stored segment

A stored segment is `(M, T, k, hc, ye)` as written: `float` on the GPU, `double` on the CPU. Define exactly, from the stored numbers:

- `T^ = T / |T|`, `N^ = perp(T^)`, and local coordinates `(x, y)` of a point about `M` in `(T^, N^)`;
- the circle (or line when `k = 0`) `C: k (x^2 + y^2) - 2 y = 0`, with centre `c = (0, 1/k)` and radius `r = 1/|k|`;
- `cosH^ = 1 - k ye` (exact real), `sinH^ = |k| hc`, and `g(x, y) = cosH^ |x| - hc (1 - k y) = max(g1, g2)` with `g1,2 = +-cosH^ x - hc (1 - k y)`;
- `E+- = (+-hc, ye)`, the stored end points.

The branch test of `profileSeg` is `g > 0` (end-point branch), evaluated in floating point. `g1 = 0` is the line through `E+` and `c`, because `hc k (1/k) = hc` and `cosH^ hc = hc (1 - k ye)`. Likewise `g2 = 0` passes through `E-` and `c`. So `W = {g <= 0}` is the cone with apex `c`, spanned by the two end-point normal rays (the strip `|x| <= hc` when `k = 0`). With `cosH^ > 0` it opens towards `M`. Write `G = sqrt(cosH^2 + sinH^2)`. The builder checks `0.99 <= G <= 1.01`, so `g1` and `g2` are `G` times the signed distances to their lines.

The reference arc `Γ` is `C ∩ W`. Its ends `Ê+-` are where the lines `g1,2 = 0` meet `C`, at angle `+-H` from the axis, with `tan H = sinH^ / cosH^`. Then

`|E+- - Ê+-| = dist(E+-, C) <= rho := |k (hc^2 + ye^2) - 2 ye|`,

because `E+-` lies on a radial line of `C`, and the curvature-form distance `|st| / (1 + sqrt(1 + k st))` is at most `|st|`. `rho` is zero for consistent data. For stored data it is a few `u hc`, and the builder computes it per segment.

(F1) If `q ∈ W`, then `dist(q, C) = dist(q, Γ)`, because the radial projection of `q` onto `C` lies on `Γ`.

## 3. Lower bound on a computed `d2`

**Arithmetic model.** Each `+`, `-` and `*` is correctly rounded, possibly contracted into an FMA. A sum of `n` product terms may be evaluated in any order: its error is at most `(n - 1) u` times the sum of the terms' magnitudes, plus each product's own error. Division and square root are within `10 u` (D3D11 allows 2.5 ulp for division, and Metal's fast math is of the same order). Other algebraic rewrites, such as distributing a product over a sum, are not covered (section 7). Every bound below holds under this model. The shader enforces a stricter one: the arithmetic of `profileSeg` and of the box test is `precise`, so it is neither contracted nor reordered (section 7).

Let `D = dist(p, Γ)`, where `p` is the query as computed (the same in both paths). Assume the domain of section 5 and the conditions of section 6, which give:

- (D1) `D >= m S` with `m = 0.24`, where `S` is the profile size. This holds because the point is outside the grid.
- (D2) `|p - M| <= D + sqrt(2) S <= 7 D`, because `M` lies on `Γ` inside the profile box.
- (D3) `hc <= 0.71 S <= 3 D`.
- (D4) No intermediate overflows, and underflow adds at most `2^-126` absolute to any product (section 6).

**Coordinates.** `w~ = fl(p - M) = (p - M)(1 + δ)` componentwise. `x~ = fl(w~ . T)` and `y~ = fl(T x w~)` each have error at most `2u |w~| |T|`, and `|T| ∈ [1 - 4u, 1 + 4u]` (section 6). So `(x~, y~)` are the exact local coordinates of a point `p'` with `|p' - p| <= 10 u |p - M| <= 70 u D`. Write `q` for `(x~, y~)` and `D' = dist(q, Γ) >= D (1 - 70 u)`.

**End-point branch.** `v = fl(dot(v~, v~))` with `v~ = (fl(|x~| - hc), fl(y~ - ye))`, so `v >= (1 - 4u) |q - E|^2 >= (1 - 4u) (D' - rho)^2`, since `|q - E| >= |q - Ê| - rho`. This holds whichever branch the test should have taken.

**Branch error.** The computed test compares `cosH~ |x~|`, with `cosH~ = fl(1 - fl(k ye))`, against `hc (1 - k y~)`. Since `|k ye| = 1 - cosH^ <= 1`, the computed `g` differs from `g(q)` by at most

`e(q) = u (4 |x~| + 3 hc + 4 hc |1 - k y~|)`,

where each coefficient covers any order and contraction. Note `hc |1 - k y~| = sinH^ |y~ - 1/k|`. So if the arc branch is taken, `g1(q) <= e(q)` and `g2(q) <= e(q)`.

**Arc branch, misclassified point.** Suppose the arc branch is taken but `q ∉ W`. Let `f = dist(q, Γ) - dist(q, C)`.

For `k = 0`: `|x~| - hc <= e(q)`, and `f <= |x~| - hc <= e(q)`.

For `k != 0`, take polar coordinates `(ρc, θ)` about `c`, with `θ = 0` towards `M`, and let `φ = |θ| - H ∈ (0, pi - H]`. Then `max(g1, g2) = G ρc sin φ`, so `ρc sin φ <= 1.0101 e(q)`. Let `Ê` be the end on `q`'s side.

- `φ <= pi / 2`, beside the cone. `|q - Ê|^2 - (r - ρc)^2 = 4 r ρc sin^2(φ/2)`, and `sin^2(φ/2) <= sin(φ) / 2`. If `ρc <= r / 2`: `f <= 2 r ρc sin^2(φ/2) / (r - ρc) <= 2 ρc sin φ`. Otherwise: `f <= |foot - Ê| <= r φ <= (pi / 2) r sin φ <= pi ρc sin φ`, where `foot` is the radial projection onto `C`. Either way `f <= 1.0101 pi e(q)`. Using D2 and D3 (`|x~| <= 7 D`, `hc <= 3 D`, `hc |1 - k y~| <= hc + 1.01 |q| <= 10.1 D`), `e(q) <= 77.4 u D`, so `f <= 250 u D`.
- `pi / 2 < φ <= pi - H`, behind the apex. Here `|x~| = ρc |sin θ| = ρc sin(pi - φ - H) <= ρc sin φ`, and `sinH^ |y~ - 1/k| <= sinH^ ρc <= 1.01 ρc sin φ` (as `sin φ >= sin H`). So `G ρc sin φ <= e(q) <= u (8.04 ρc sin φ + 3 hc)`, which gives `ρc sin φ <= 3.04 u hc` and `ρc <= 3.04 u hc G / sinH^ <= 3.1 u r`. Then `f <= 2 ρc <= 6.2 u r`, and `D' >= r - ρc`, so `f <= 6.3 u D`.

So in the arc branch, `s := dist(q, C) >= D' - 250 u D`, whether or not `q ∈ W`.

**Arc branch, value.** Let `a = |k| ρc` (for `k = 0`, `a = 1`). Exactly, `A = 1 - 2 k y + k^2 |q|^2 = a^2`, `s = |a - 1| / |k|`, `|st| = s (1 + a)` with `st = k |q|^2 - 2 y`, and the evaluator's denominator is `1 + sqrt(A) = 1 + a`. So the exact quotient is `+-s`.

- Numerator. `st = k x^2 + k y^2 - 2y` has three product terms, so its error is at most `5u (|k| |q|^2 + 2 |y|)`. With `|q| <= 7.01 s` (D2, `D'` and the bound above) and `|k| s = |a - 1| <= 1 + a`: `|k| |q|^2 <= 49.2 s (1 + a) = 49.2 |st|` and `2 |y| <= 14.1 |st|`. The relative error is at most `320 u`.
- Denominator. The terms of `A` are `1`, `2 k y`, `k^2 x^2` and `k^2 y^2`. Their products carry at most `u` (`2ky`) and `5u` (`(k k)(x x + y y)` or `k^2 x^2 + k^2 y^2`). So `|A~ - A| <= EA := u (3 (1 + 2 |k y| + k^2 |q|^2) + 2 |k y| + 5 k^2 |q|^2)`. Because `|y| <= 1/|k| + ρc` and `|q| <= 1/|k| + ρc`, `|k y| <= 1 + a` and `k^2 |q|^2 <= (1 + a)^2`, so `EA <= u (3 + 8 (1 + a) + 8 (1 + a)^2) <= 19 u (1 + a)^2`.
  - The square root's absolute error is at most `min(sqrt(EA), EA / (2a))`. Divided by the denominator `1 + a`, this is at most `sqrt(19 u) = 4.36 sqrt(u)`, reached at `a -> 0`, the circle centre. This is the dominant term. It comes from cancellation in `1 - 2ky + k^2 r^2` at the centre, which a large-radius arc can place outside the grid. Away from the centre it falls off as `9.5 u (1 + a) / a`, which is at most `19 u` on the convex side (`a >= 1`).
- Square root, the `1 +`, the division and the final square add `22 u` (`10 u` each for division and square root).

So in the arc branch `sqrt(v) >= s (1 - 4.36 sqrt(u) - 350 u)`.

**Combined.** For either branch, `sqrt(v) >= D (1 - ε0)` with

`ε0 = 4.36 sqrt(u) + 350 u + 250 u + 70 u + rho / (m S)`.

| | `u` | `rho` allowed | `4.36 sqrt(u)` | rest | `ε0` | `ε` used |
|---|---|---|---:|---:|---:|---:|
| GPU | `2^-24` | `2^-18 hc` | `1.064e-3` | `5.7e-5` | `1.13e-3` | `2^-9 = 1.953e-3` |
| CPU | `2^-53` | `2^-30 hc` | `4.8e-8` | `2.8e-9` | `5.1e-8` | `2^-22 = 2.38e-7` |

The `rho` term uses D3: `rho / (m S) <= rho / hc · 0.71 / 0.24 <= 3 rho / hc`. Double data from `Encode` has `rho` of a few `1e-16 hc`. Its `float` rounding perturbs `rho` by at most about `7 u hc = 2^-21.2 hc`, below the `2^-18` limit. The GPU column's rest includes the underflow charge of D4: `k k` flushed to zero adds at most `2^-35` to `A`, and the square root turns that into at most `sqrt(2^-35) = 2^-17.5 = 5.4e-6` in the denominator, which is at least 1 (section 6). The margin is `ε / ε0 = 1.73`.

So for every segment in the node, `v >= (1 - ε)^2 D^2`.

## 4. The box test

The node box `B` contains `Γ` for every segment in the node (section 6), so `D >= dist(p, B) =: b`. The computed `b2~ = fl(dot(e~, e~))` with `e~ = max(fl(lo - p), fl(p - hi), 0)` satisfies `b2~ <= b^2 (1 + 5u) + 2^-148`. The signs are exact, because `fl(a - c)` has the sign of `a - c`.

The emitted test is

`skip  iff  fl(dot(e, e)) > fl(cur * sigma)`

with `fl(cur sigma) >= cur sigma (1 - u)`. Skipping is then safe if `(1 - ε)^2 (1 - u) sigma / (1 + 5u) · cur >= U(cur)`, the `2^-148` being negligible against `cur > 2^-69`. The `tau` term is absorbed too: in the domain `cur >= (1 - ε)^2 (m S)^2` and `tau <= 1.1e-12 S^2`, so `tau (1 + 4u) <= 2.1e-11 cur`. So

`sigma = (1 + alpha (1 + 4u) + 3e-11) (1 + 7u) / (1 - ε)^2`, evaluated in double and rounded up to the storage format (one `float` step up if the rounded value is below, or two `double` steps up).

| | `alpha` | `sigma` before storage | `sigma` stored |
|---|---|---|---|
| GPU | `fl32(2e-5)` | `1.0039382212314192` | `1.0039383172988892` (`float`) |
| CPU | `1e-9` | `1.0000004778673302` | two `double` steps above that |

The GPU skips a node only when its box is about 0.2% farther (in distance) than the running minimum. The CPU margin is about 2.4e-7.

## 5. Per-query domain

The hierarchy is used for `p` only if both hold. Otherwise the full loop runs, through the same call site.

1. `p` is outside the grid, as the existing test computes it. Grid origin and extent are within `2^12 S` of 0 (section 6), so the rounding of `floor((p - g.xy) / g.z)` moves the grid border by at most `3 · 2^12 S u <= 7.4e-4 S` on the GPU. The grid covers the profile box plus `0.25 S`, so D1 holds with `m = 0.24`.
2. `|p.x - cx| <= R` and `|p.y - cy| <= R`, where `c` is the profile box centre and `R = 2^12 S`. A NaN or infinite `p` fails this.

## 6. Per-profile conditions and the box

A profile gets `nodeCount > 0` only if all of these hold, checked in double in the builder. Otherwise `nodeCount = 0` and the full loop runs everywhere, as today.

- `S ∈ [2^-32, 2^32]`, and grid origin and extent within `2^12 S` of 0.
- Per segment, from the stored values (the `float` values for the GPU hierarchy, the double `Seg` for the CPU):
  - `hc > 0`, everything finite, and `|T| ∈ [1 - 4u, 1 + 4u]` in that format's `u` (rounding a unit vector to `float` gives at most `1.5u`);
  - `|k| S <= 2^24`;
  - `cosH^ = 1 - k ye >= 1/8`, which covers the shipped builder's `0.9 pi` arcs (`cos(0.45 pi) = 0.156`);
  - `0.99 <= G <= 1.01`;
  - `rho <= 2^-18 hc` (GPU), `rho <= 2^-30 hc` (CPU).

Magnitudes, for D4. In the domain `|w|, |x|, |y| <= 2^13 S`, so `r2 <= 2^27 S^2`, `|k| r2 <= 2^51 S`, `k k <= 2^48 / S^2` and `k^2 r2 <= 2^75`. With `S ∈ [2^-32, 2^32]` every intermediate is below `2^112`. Also `v <= 2^90`, far below the `1e30` sentinel (`2^99.7`). Underflow: in `float`, a product below `2^-126` loses at most `2^-126` absolute. In `A`, `k k` is multiplied by at most `2^27 S^2 <= 2^91`, which gives an absolute error below `2^-35` in `A`. Through the square root, this is at most `2^-17.5 = 5.4e-6` in the denominator, which is at least 1. That is charged in `ε0` (section 3). In `st`, it is below `2^-126` against `|st| >= s >= 0.24 S >= 2^-35`. In the box test it is below `2^-148` (section 4).

Segment box. Take the box of `E+-`, `Ê+-` and the axis extrema of `Γ`. These are computed in double in the local frame, as `P(θ) = M + (sin θ / |k|) T^ + sgn(k) (2 sin^2(θ/2) / |k|) N^`, for `θ = +-H` and for each axis's extremum angle when it lies in `(-H, H)`, with `H = atan2(sinH^, cosH^)`. These are points of `C`, computed without cancellation as `k -> 0`. The box is widened by `w = 2^-40 (|Mx| + |My| + hc)`, which covers the double arithmetic:

- `H` and each extremum angle are within `4 u_d` relative. A wrong angle moves `P` along `C` by at most `4 u_d r H <= 6.4 u_d hc`, since `r H <= 1.6 hc` for `H <= 1.45`. So any part of the arc beyond a computed end, or an extremum misjudged as outside `(-H, H)`, lies within that distance of a box point.
- `sin`, `/`, the rotation into world coordinates and `T^ = T / |T|` add at most `12 u_d (|M| + 1.6 hc)`.
- The total is below `40 u_d (|M| + hc) = 2^-47.7 (|M| + hc)`, under `w` by a factor of 200.

For the GPU the widened box is then rounded outward to `float`. Node boxes are unions of these. Nothing here uses the centre and radius as stored numbers, so near-flat arcs (tiny `k`) lose no precision.

## 7. Enforcement on each backend, and limits

- In `profileSeg` and in the far loop's box test, every `+`, `-` and `*` is in a `precise` declaration. `dot` is written out as products, because SPIR-V `OpDot` does not carry the qualifier. shaderc turns `precise` into SPIR-V `NoContraction`, and SPIRV-Cross keeps it on every backend. The HLSL output declares each such operation as a `precise` temporary, which FXC must not reorder or contract ([HLSL variable syntax](https://learn.microsoft.com/en-us/windows/win32/direct3dhlsl/dx-graphics-hlsl-variable-syntax)). The GLSL 4.1 output does the same with GLSL `precise`. The MSL output calls `spvFAdd`, `spvFSub` and `spvFMul`, which are `[[clang::optnone]]` wrappers around `fma(a, b, 0)` and similar, so each operation is rounded on its own. `docs/research/extrude/bvh/shader` checks this on the real library: 39 `precise` statements in HLSL and GLSL, 41 wrapper calls in MSL, and no `dot` left in `profileSeg` or the box test.
- Division and square root are not covered by `precise`. D3D11 and GLSL 4.x bound them at a few ulp, inside the `10 u` of section 3. Metal compiles the library with fast math by default (`newLibraryWithSource:options:` gets no options), and its fast `sqrt` and division accuracy is not something this derivation can rely on. **So on macOS the hierarchy is disabled: `nodeCount = 0` in the uniform row, and the full loop runs as today.** Enabling it on Metal needs either safe math for the library or `precise::sqrt` and `precise::divide` in the translated source. That is a separate, measured change.
- The far branch has one `profileSeg` call site. The full loop (`nodeCount = 0`, or a query outside the domain) and the traversal run through the same loop body, so they share compiled code. The in-grid branch has its own call site, but it never mixes with the far branch for one query.
- The `precise` qualifiers can change `profileSeg`'s results by an ulp compared with 0.3.0's compiled code, which may have contracted. This applies in the grid as well. Equality with the 0.3.0 binary was never guaranteed, because a changed program can compile differently. Spec 6.4's native value comparison measures it.
- `cosH^ >= 1/8` excludes arcs above about 0.92 pi, which the shipped builder never makes. A stored profile with such arcs gets no hierarchy.
- Flushing denormals to zero can only lower `tau` in the tie test, which keeps Lemma 1's `U` an upper bound. In the domain every `d2 >= (0.24 · 2^-32)^2 > 2^-69`, a normal `float`, so `cur` and `v` are never flushed.

## 8. Empirical checks (not a proof)

Reproduce with `bash docs/research/extrude/bvh/run.sh` (Node 22 and a .NET 10 SDK; set `DOTNET` if it is not on the path). It writes `fixtures.json` from the research curve generators, then `equality_results.txt`, `epsilon_results.txt` and `shader_results.txt` next to the script. The translated shaders are in `shader_out/`.

- Float32 emulation of `profileSeg` (`epsilon/`) on 32 fixtures: the three B-spline profiles as shipped chords and as bisection biarcs at 1e-4 and 1e-5, the `profile.mjs` set, the 0.3.0 numeric cases, a profile 1000 units from the origin, and one 1e-4 in size. Half the queries are near arc centres. The largest relative deficit of `sqrt(v)` against the double-precision distance to `Γ` is `3.45e-4`, near the centre of an arc on `blob40` biarcs. That is the `sqrt(u)` term of section 3 at `1.4 sqrt(u)`, below `ε0 = 1.13e-3`.
- Hierarchy against the full loop (`equality/`): 110,000 points per fixture, 55% to 64% outside the grid. The points include grid borders, node box faces, axis lines out to 100 `S`, and a radial spread out to 30 `S`. There are zero bitwise differences on the CPU (`double`), using `ProfileField.Distance` itself. There are zero differences in value or sign decision in a float32 emulation of the shader's single-call-site far loop, reading the texels `WriteTexels` produces.
