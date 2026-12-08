# FRep Extrude: geometry and research evidence

Research date: 2026-12-07. Companion to [the implementation plan](extrude-plan.md). Repository inspected at `58f840f77957fa1954ba649771321d5846d04bd1`. This is a research artifact, not an implemented command or a GPU performance claim.

## Recommendation

Use a preserved source profile plus a canonical planar boundary made of exact line segments and circular arcs, with certified approximation of other spans. Compute the true Euclidean signed distance to that canonical boundary, accelerate it in profile coordinates, and combine it with the extrusion interval. Make the approximation tolerance part of the geometry definition. Keep source geometry so tightening tolerance is possible without approximating an approximation.

Start evaluator development with native lines/arcs and establish certified rational-Bezier-to-line subdivision as the reliable fallback. After cross-review of the GPU experiments, include certified tangent-matching biarcs in the command implementation phase rather than postponing them past the first feature release. Native circles/arcs stay exact throughout. The benefit of arcs is not just fewer segments: their normal varies continuously inside each arc, and tangent-matching joins avoid the shading creases introduced by a polyline. General biarc joins still have curvature jumps. Positional tolerance alone is insufficient to guarantee good zebra stripes or accurate small fillets.

This agrees with [Dan Cascaval's comment on Issue #65](https://github.com/sampotter/freppuccino/issues/65#issuecomment-7439760458): reduce general curves to tractable primitives on the CPU and avoid scanning every segment at every field query. The important additions are explicit region semantics, certified error, separate distance/sign acceleration, and a coherent field contract.

## What prior art actually contributes

| Source | Useful contribution | Limit for this project |
|---|---|---|
| [Quilez, 2D distance functions](https://iquilezles.org/articles/distfunctions2d/), linked by Dan | Polygon distance and sign are a practical brute-force reference | Linear scan; arbitrary curve soup still needs region construction. Page was unavailable to the research browser; do not claim an independent source-code audit here. |
| [Vello](https://github.com/linebender/vello), [Levien's architecture presentation](https://www.datocms-assets.com/98516/1707130683-levien_2023.pdf), [concrete coarse shader](https://skia.googlesource.com/external/github.com/linebender/vello/%2B/161a31cc3897715efa6adcaae71f3c537a7a281d/shader/coarse.wgsl) | Tiling, compact per-tile work, and a precomputed winding backdrop | A path-coverage rasterizer, not a ready-made arbitrary-query Euclidean SDF evaluator. A segment that does not touch a tile can still be its closest boundary. |
| [Keeter, SIGGRAPH 2020](https://www.mattkeeter.com/research/mpr/), [Fidget](https://www.mattkeeter.com/projects/fidget/) | Conservative interval evaluation can prune empty regions and simplify expressions over regions | General expression rendering machinery is a larger project than extrusion. Borrow certificates and spatial locality; do not require replacing Freppuccino's evaluator. |
| [Lengyel, JCGT 2017, GPU-Centered Font Rendering](https://jcgt.org/published/0006/02/02/paper.pdf) | Robust quadratic root eligibility for winding; horizontal/vertical bands stored separately from geometry | Coverage and antialiasing are not distance. Transferring the idea to arcs needs an arc-specific endpoint/tangency rule. |
| [Historical GLyphy presentation](https://behdad.org/doc/glyphy-slides.pdf), [current GLyphy repository](https://github.com/behdad/glyphy) | Historical arc-spline distance rendering is directly relevant | As checked in December 2026, current main describes a Slug-based quadratic renderer and deprecation in favor of HarfBuzz GPU. Pin a historical revision before borrowing arc-SDF code. |
| [Aichholzer et al., Computational and Structural Advantages of Circular Boundary Representation, section 3](https://www.ag.jku.at/pubs/201xaahjrs.pdf) | Arc approximation with error estimates from the circle's implicit equation and Bernstein coefficients; favorable approximation order under stated smoothness assumptions | Finite sweep membership, rational denominators, and two-sided coverage must still be handled. Its medial-axis convergence claims need stronger assumptions than positional closeness. |
| [Sir, Feichtinger and Juttler, CAD 2006](https://doi.org/10.1016/j.cad.2006.02.003) | Compares biarc and PH-quintic approximations, including offset behavior | Better offset approximation is not a global CAD fillet algorithm; a PH representation adds complexity and lacks the simple arc distance formula. |
| [Levien, Flattening Quadratic Beziers](https://raphlinus.github.io/graphics/curves/2019/12/23/flatten-quadbez.html) | Efficient allocation/subdivision ideas, and links to derivative-based error bounds | Do not transplant nonrational quadratic error formulas to rational high-degree NURBS. |
| [CGAL 2D arrangements](https://doc.cgal.org/6.0.2/Arrangement_on_surface_2/index.html), [regularized Boolean operations](https://doc.cgal.org/latest/Boolean_set_operations_2/index.html) | Explicit arrangement faces and canonical boundaries, including circular arcs | A conceptual reference and potential fallback dependency, not a reason to introduce a second native geometry stack before evaluating Rhino's kernel. |
| [msdfgen](https://github.com/Chlumsky/msdfgen) | Distinguishes ordinary SDF, perpendicular distance, multichannel distance, and MTSDF | MSDF median reconstruction is intended for crisp rasterized corners. It does not establish the conservative Euclidean field required by the mesher. |
| [Frisken et al., Adaptively Sampled Distance Fields, 2000](https://doi.org/10.1145/344779.344899) | Adaptive field caches are a plausible shared accelerator for curves, surfaces, and meshes | Sampling/interpolation error and topology remain obligations. Cache values are not automatically safe marching steps. |
| [Galin et al., Segment Tracing, 2020](https://doi.org/10.1111/cgf.13951) | Local Lipschitz bounds reduce field queries and accommodate more general fields | A local bound must hold over the whole proposed segment. Pointwise gradient normalization does not supply that proof. |
| [Hubert-Brierre et al., Accelerating Signed Distance Functions, 2025](https://perso.liris.cnrs.fr/eric.galin/Articles/2025-lod.pdf) | Recent tree-local proxy and level-of-detail acceleration; explicitly distinguishes conservative, Lipschitz and metric fields | Its sections 3–4 demonstrate inflation artifacts and restrict discontinuous proxies below smooth operators. Preserving the original surface before an operator does not establish equivalent behavior after that operator. |
| [Jacobson et al., Generalized Winding Numbers, 2013](https://users.cs.utah.edu/~ladislav/jacobson13robust/jacobson13robust.html), [Barill et al., Fast Winding Numbers, 2018](https://doi.org/10.1145/3197517.3201337) | Future sign classification for imperfect triangle inputs, with hierarchical acceleration | Winding is not Euclidean distance. Approximate winding near its classification threshold needs refinement. Orientation and intended solid semantics still matter. |
| [Feng and Crane, Signed Heat Method, SIGGRAPH 2024](https://nzfeng.github.io/research/SignedHeatMethod/index.html) | Generalized signed distance for incomplete/noisy geometry; useful future repair/reconstruction mode | Solving a global discretized problem and inferring a shape is a different contract from preserving a valid CAD boundary to model tolerance. |

## The mathematical contract

Let R be a regular closed planar region, including holes and multiple components. Let s(q) be negative inside R and equal in magnitude to distance to its actual boundary. For the extrusion from z=0 to z=h, define a=min(0,h), b=max(0,h), and

`w = abs(z - (a+b)/2) - (b-a)/2`

`D(q,z) = length(max((s(q),w),0)) + min(max(s(q),w),0)`.

This is the exact Euclidean signed distance to the Cartesian product R x [a,b], in an orthonormal local frame. Outside both factors, squared distances add; outside one, only that factor contributes; inside both, the nearer side wall or cap determines distance. Just using `max(s,w)` is a valid 1-Lipschitz implicit field but underestimates exterior corner distance. Reject zero height as a non-solid, normalize negative height without changing the profile fill, and retain the selected plane normal to define its sign.

Under a nonsingular affine transform A, `sigma_min(A) * D(A^-1 p)` remains 1-Lipschitz and preserves the transformed surface. It is generally not exact world-space distance under nonuniform scale or shear. Geometry deviation transforms by at most `sigma_max(A) * epsilon`, not sigma_min. A future radius-in-world-units fillet must account for that distinction.

There are three different quantities worth preserving in the eventual architecture:

1. A signed modeling value with the intended zero set and gradients.
2. An interval enclosing an uncertain source-distance or field value.
3. A conservative step or empty-cell certificate.

For the initial command, exact SDF evaluation of the canonical approximation can serve as both (1) and (3), consistent with the existing CPU/shader contract. Do not subtract the approximation tolerance from the modeling value or replace it with `sign(d)*max(abs(d)-epsilon,0)`: the former offsets the shape, while the latter creates a volume of zero values and destroys useful normals. If later choosing to march against the original source rather than the canonical approximation, add separate interval/step APIs and refine ambiguous near-surface queries.

Given a proven two-sided boundary Hausdorff error epsilon, unsigned boundary distances differ by at most epsilon, by the triangle inequality. A signed-error claim also requires consistent region classification away from the error neighborhood. Topology and sign cannot simply be inferred from a small fitting residual. Hard min/max are nonexpansive in the input values; Freppuccino's quadratic smooth min is monotone with nonnegative input derivative weights summing to one. Thus a uniform scalar error budget can propagate through these operators, but a bound on field error is not automatically the same as a bound on zero-surface displacement at a degenerate gradient.

## Turning unordered curves into a region

The first implementation spike must resolve region semantics before GPU work:

1. Duplicate the selected curves and retain source object IDs, source geometry, units, plane and tolerances. Work in a recentered orthonormal 2D frame in CPU doubles. Do not derive fill from selection order or original curve direction.
2. Establish one common plane for a profile. Multiple islands in this plane are supported. Planarity checks must cover the curve, not only endpoints. For positive-weight rational Bezier spans, the control-point plane-distance bound is sufficient; subdivision can tighten it. Curves outside the allowed planar tolerance need an explicit diagnostic. The default must not silently project an arbitrary 3D loop.
3. Separate endpoint joining tolerance, planarity tolerance, approximation tolerance, floating-point encoding allowance, and topology clearance. Record every endpoint correction. Joining must create shared endpoints, not two endpoints merely declared close. Avoid transitive tolerance clustering that turns a chain of tiny gaps into a large unbounded movement.
4. Join compatible open pieces into loops. Split true intersections and overlaps using the geometry kernel. Node valence above two, duplicate edges, tangential contacts and self-intersections need arrangement semantics rather than a greedy nearest-endpoint walk. Preserve deliberately sharp corners and discontinuities.
5. Use a deterministic fill rule. Recommended initial rule: even-odd for the complete closed contour set, independent of direction, giving alternating nested holes/islands. For intersecting closed loops this is XOR, which must be documented; if the product wants union-of-profiles, expose a separate union rule rather than silently mixing policies. For ambiguous crossing open networks, either select bounded faces in an explicit region preview or refuse with offending locations; the intended fill is not recoverable from unordered geometry alone.
6. Construct arrangement faces, classify them by the selected rule, and retain only edges separating filled from empty faces. An edge with filled faces on both sides is not a boundary. Duplicates must obey an explicit policy before fill: reject/report exact duplicated inputs or normalize with a clearly defined multiplicity rule. Blind deduplication changes parity semantics.
7. Extract canonical oriented loops with shared vertices. Use a known interior face point for containment; a loop centroid can lie outside a concave loop. Verify that approximation/quantization preserves face adjacency, loop nesting, crossings and minimum resolvable clearances. Tighten locally or report ambiguity rather than deleting a small hole or thin wall.

Rhino's [CreateBooleanRegions](https://developer.rhino3d.com/api/rhinocommon/rhino.geometry.curve/createbooleanregions) already trims and splits overlapping curves, with overloads for all regions or regions selected by points, and `combineRegions` controls merging. It operates on projections to a plane, so the caller must validate planarity first. Its all-regions output must not simply be unioned if that would fill intended holes. Verify actual nesting, duplicate, tangency and region-index behavior in Rhino 8 and 9; the API description alone is not evidence that the desired fill contract is met.

General arrangements can have quadratic intersection complexity. Cap memory/time and support cancellation with an actionable unresolved-geometry result. An arbitrary-input promise cannot imply both unrestricted adversarial complexity and bounded interactive preprocessing time.

## Certified approximation

Rhino provides [ConvertSpanToBezier](https://developer.rhino3d.com/api/rhinocommon/rhino.geometry.nurbscurve/convertspantobezier) and [ToArcsAndLines](https://developer.rhino3d.com/api/rhinocommon/rhino.geometry.curve/toarcsandlines). The latter explicitly defines tolerance as deviation from **arc midpoints** to the curve. Treat its output as a candidate, not an established global error certificate.

### Reliable line fallback

Convert NURBS knot spans into rational Bezier spans without changing their locus. Subdivide homogeneous controls by de Casteljau. For a span whose normalized weights are all positive, its curve is in the convex hull of the Euclidean control points. Let L be the finite chord between its endpoints and let e be the maximum control-point distance to L.

The radius-e capsule around L is convex, so it contains the entire curve. Conversely, for each point on L, continuity of projection along the chord guarantees a curve point with that same axial coordinate; its perpendicular distance is at most e. Thus the two-sided Hausdorff distance is at most e. For a degenerate chord, the bound is simply distance from the controls to its single endpoint. Distance to the infinite supporting line is insufficient: a collinear curve can reverse far beyond its endpoints.

Accept if the bound is within the allocated fit tolerance; otherwise split. Preserve the source parameter interval for each accepted chord. Cap depth and work; reaching the cap produces an unresolved result, never forced acceptance. The proof is in real arithmetic. Production needs outward-rounded interval operations or a derived rounding allowance for subdivision, division and distance evaluation. The supplied experiment is ordinary float64 and does not establish those machine-level guarantees.

The positive-weight precondition must be checked. All-negative homogeneous weights can be globally sign-flipped. Mixed-sign representations need denominator interval analysis and further homogeneous subdivision to obtain valid bounds; if the denominator stays strictly positive or strictly negative on a compact span, sufficiently fine subdivision can establish same-sign Bernstein weights. A denominator zero requires singularity analysis or repair before using this path; do not conflate a removable representation singularity with valid bounded weights. A finite regular curve that remains uncertified within the work budget needs a general rational interval fallback or an explicit unresolved diagnostic, not application of the convex-hull proof outside its assumptions.

### Certified arcs and biarcs

Retain actual line/arc primitives directly, with an encoding error budget. Split arcs at extrema for monotone crossings and tight bounds, and keep sweep direction explicit. Near-straight arcs need a stable endpoint/bulge or local representation to avoid cancellation from huge circle centers; a line fallback is allowed only within the geometric and angular budget.

For general smooth spans, fit a biarc preserving endpoint positions and tangents, splitting at corners, cusps and problematic inflections. Choose candidates from Rhino or a dedicated fitter. Then certify the finite pieces independently. Two viable certificates are:

* A circle-residual interval: bound `|C(t)-center|^2-r^2` with Bernstein coefficients and a positive rational denominator bound; turn this into radial error. Prove angular sweep membership, endpoint correspondence and reverse coverage, as radial proximity to an infinite circle alone is insufficient.
* A common-parameter bound: write the source as X/W and a rational quadratic arc as Y/V. On a paired interval, Bernstein-bound the numerator `X*V-Y*W` and divide by positive lower bounds for W and V. This bounds pointwise error, hence both Hausdorff directions. It can be pessimistic because two parametrizations of the same locus need not agree; subdivide with consistent paired intervals or fall back to lines.

The circle-residual idea has direct academic precedent in Aichholzer et al. The common-parameter construction follows elementary rational algebra and the Bernstein convex-hull property; it is a proposed implementation technique, not a completed benchmark. Neither should be described as proven production code until rounding and degeneracy handling are implemented.

Tangent error must have a separate budget for smooth parts of the source; never round a source corner merely to meet a normal criterion. Geometry approximation and float encoding both need topology checks after their final representation is known. Bit-identical shared vertex coordinates help avoid crossing inconsistencies, but arc parameters must also describe those same endpoints to the required precision.

## Why not solve arbitrary NURBS distance in every shader sample?

For a polynomial degree-n Bezier curve, stationary squared distance gives a polynomial of degree at most 2n-1. A cubic therefore generally requires solving a quintic, not a single robust closed-form shader expression. For a rational degree-n span C=X/W, the stationary numerator is `(X-pW) dot (X'W-XW')`, degree at most 3n-2. Endpoints must also be considered. Numeric root isolation/subdivision is possible; it is not mathematically intractable, but all roots, repeated roots, denominator behavior and GPU divergence make it an expensive baseline.

A better advanced option is a source-span BVH with certified distance intervals. Lower bounds come from positive-weight control hulls or interval boxes; upper bounds come from evaluated source points. Refine only spans whose lower bounds can beat the current upper bound, stopping at a query-specific error. Use this for CPU reference checks, optional high-accuracy queries, and a future near-surface GPU path. Retaining source-span IDs in the canonical profile leaves that option open.

## Sign and acceleration obligations

Distance queries may prune a feature only when its lower distance bound exceeds the current upper bound. Sign queries ask whether a ray crosses a feature, which is unrelated to whether that feature is nearby. For example, a point well inside a large circle has no nearby boundary but still has negative sign.

A reliable reference design is a boundary BVH for distance and monotone y-bands for crossings. The reviewed implementation plan uses a candidate grid with global BVH fallback, and nearest-feature orientation as the fast sign path for regular canonical boundaries. That sign argument holds in real arithmetic; the prototype's 60-degree corner heuristic does not establish floating-point robustness. Keep independent analytic crossing available for uncertain nearest-feature comparisons, with the same numerical error contract on CPU and GPU.

For crossing evaluation, use a half-open y interval `[minY,maxY)` for each nonhorizontal monotone edge; count a crossing only when its x is to the right of the query. Horizontal segments contribute none. At a local extremum, the paired incidences cancel or count twice for parity; at a regular shared endpoint exactly one incident span participates. Split arcs into monotone pieces so the chosen circle-root branch is unambiguous. Near a boundary, distance and sign logic must use the same encoded geometry; a broad epsilon-based crossing toggle is not a robust predicate.

A grid accelerator needs two independently valid lists: possible nearest-boundary candidates and crossing/backdrop information. If a cell has center c, radius rho, and a known nearest distance d(c), a feature with distance at c greater than d(c)+2*rho cannot be nearest anywhere in the cell, by two applications of the triangle inequality. The candidate set must include all remaining possibilities, including features outside the cell. Bounds and rounding require inflation. A nearest-feature ID stored only at the center is not sufficient.

When using sampled field values as a cache, a center sample d(c) of a 1-Lipschitz field supplies the interval `[d(c)-rho, d(c)+rho]` for the whole cell. Add sample error to rho. A cache that cannot prove a sign or safe step must evaluate/refine the analytic boundary. Empty candidate lists, allocation overflow or traversal limits must fall back; they must not return infinity.

Even a valid per-cell distance lower bound cannot simply replace the modeling value: `sign(d(c))*(abs(d(c))-length(p-c))` may jump across cell boundaries. Offset and smooth Boolean operations can expose these jumps as artificial surfaces. A lower distance-to-AABB bound outside a profile atlas has the same limitation. Either use the accelerator solely to find the exact nearest feature, or apply conservative interval reasoning to the complete downstream expression before skipping evaluation. Primitive-only safety is not sufficient after arbitrary modeling operations. This concern also appears explicitly in [Accelerating Signed Distance Functions, sections 3–4](https://perso.liris.cnrs.fr/eric.galin/Articles/2025-lod.pdf), which distinguishes discontinuous conservative proxies from Lipschitz-compatible acceleration.

## Reproducible experiments

Run `python docs/research/extrude/geometry_experiments.py` from the repository. Requires NumPy; this run used Python float64 arithmetic and NumPy 2.4.6, seed 6507. Results are in [geometry_results.json](research/extrude/geometry_results.json). These are standalone numerical experiments, not unit tests. Scripts and results have been preserved in `docs/research/extrude/`; initial scratch copies also remain in the gitignored artifacts directory.

The subdivision experiment used five deliberate cases and twenty seeded random rational Bezier curves of degree 2 through 7, positive weights from 0.01 to 100, at tolerances 0.1, 0.01 and 0.001: 75 configurations. Each accepted leaf was sampled at 257 parameter values. No sampled source-to-own-chord distance exceeded its capsule certificate; the largest measured/certificate ratio was 0.933856. Sampling supports the implementation experiment; the geometric proof above is the reason the real-arithmetic bound holds.

| Fixture | Segments at tolerance 0.01 | Maximum capsule bound | Maximum sampled distance to own chord |
|---|---:|---:|---:|
| S-shaped cubic | 20 | 0.00833640 | 0.00597148 |
| Rational quarter circle | 12 | 0.00942155 | 0.00469963 |
| Cubic with weights 1, .01, 100, 1 | 7 | 0.00666223 | 0.00408891 |
| Closed cubic loop | 32 | 0.00344181 | 0.00253581 |
| Collinear reversing cubic | 11 | 0.00643921 | 0.00189762 |

The quarter circle should use one exact arc in the actual command, rather than these fallback chords. The experiment deliberately exercised the rational subdivision path.

Three analytic counterexamples guide implementation:

* Cubic controls `(0,0),(0,10),(1,-10),(1,0)` have zero midpoint deviation from the chord, but maximum deviation `5/sqrt(3) = 2.886751...`. Endpoint/midpoint checking can accept a badly wrong curve.
* Sample the circle SDF `sqrt(x*x+y*y)-0.1` at corners of `[0,1]^2`. At `(0.1,0.1)` bilinear interpolation gives `0.0941421`; the exact value is `0.0414214`. Treating the interpolation as an exact marching distance overestimates by 2.27279x. Its gradient norm at the origin is sqrt(2), so exact corner samples do not make the interpolant 1-Lipschitz.
* Union rectangles `[-2,.5] x [-1,1]` and `[-.5,2] x [-1,1]`. At `(.5,0)`, distance to an input edge is zero, but the canonical union SDF is -1. Raw edge distance plus a union sign creates an internal false zero.

An additional topology illustration compares a unit disk with a concentric annulus whose inner radius is .0005. Their **solid sets** are Hausdorff-close by .0005, yet their center signed distances are -1 and +.0005. This is not a counterexample to the boundary-distance theorem: their boundary sets are not that close. It shows why solid-set fitting residuals cannot replace boundary/topology validation.

A second experiment, `python docs/research/extrude/source_refinement.py`, implements the proposed source-query branch-and-bound without a root solver. Positive-weight control-point AABBs supply lower bounds; evaluated endpoints and midpoints supply upper bounds. It subdivides the currently most promising rational span until the global interval width is at most .001. Seed 6508 selects 50 near-curve and 50 general queries on each of three curves. All 300 queries reached the requested width; details are in [source_refinement_results.json](research/extrude/source_refinement_results.json).

| Source fixture | Median visited nodes | 95th percentile | Maximum | Maximum interval width |
|---|---:|---:|---:|---:|
| S cubic | 25 | 87.1 | 93 | .00099674 |
| Weighted cubic | 15 | 63.3 | 89 | .00099466 |
| Closed cubic | 23 | 129.1 | 227 | .00099666 |

The reference was 200,001 uniform parameter samples per curve, not an exact minimum. No computed lower bound exceeded that sampled minimum. In one weighted-curve case the adaptive method found a point .00022034 closer than that dense reference, illustrating why uniform sampling should not be labeled ground truth for strongly nonuniform rational parametrizations. The node-count tail supports retaining this technique for reference checks or selectively refined queries before considering it for every raymarch sample. Python timings are recorded in the JSON for reproducibility but are not GPU estimates. Machine-level certification still requires outward rounding.

Not measured here: actual Rhino fitting behavior, certified biarc performance, float32 shader parity, GPU timing, source-curve point edits, and native kernel behavior near tangencies. These are explicit implementation gates, not implied successes.

## Compatibility with later milestones

### Optional research direction: an interval atlas shared by reference geometry

A stronger version of the distance-texture idea stores samples with certified errors, rather than treating interpolated samples as geometry. For an exact 1-Lipschitz signed field s and samples `s(ci)` with error ei, each nearby sample gives

`Ii(p) = [sample_i - ei - length(p-ci), sample_i + ei + length(p-ci)]`.

Intersect these intervals for a tighter enclosure of s(p). Propagate lower and upper endpoints through monotone extrusion and CSG functions; negate/swap endpoints for subtraction. For an offset, subtract the offset from both endpoints. If the complete world-space expression is known 1-Lipschitz and its interval excludes zero, the minimum absolute interval endpoint is a safe step. Otherwise refine the relevant source queries until the value/zero-set decision meets the requested tolerance. In particular, do not evaluate CSG on a scalar primitive lower bound.

This could accelerate a future line/arc, mesh-triangle, or trimmed-surface distance provider without changing the modeled zero set. Unlike a fixed narrow-band atlas, changing an offset or blend width would trigger refinement where needed rather than expose stale scalar values. The cache is in reference coordinates; transforms reuse it, subject to the established transformed metric bounds. Nonlinear warps require the same region/stretch analysis as the underlying evaluator, and are not automatically covered by the simple 1-Lipschitz argument.

This is a proposed synthesis of Lipschitz distance bounds, interval CSG and adaptive field caches. It is mathematically justified under the stated assumptions, but no GPU implementation or speedup has been measured. Adopt only after the exact candidate-list/BVH baseline is profiled. Its costs include additional interval evaluation in the scene DAG, uncertain-query divergence, and cache memory; those can outweigh fewer nearest-feature queries for small profiles.

For closed meshes, use a closest-triangle BVH plus a separately chosen inside/outside policy. Valid oriented watertight inputs allow conventional sign; generalized winding and reconstruction belong to a clearly labeled repair path for defective inputs. For BReps, retain trimmed patches and source provenance. A tessellated proxy can accelerate queries, but its certificate must include trimmed boundaries, seams and surface approximation; the easiest nearest untrimmed surface is not necessarily a valid closest point on a trimmed face.

The reusable investment is immutable reference geometry, local transforms, hierarchical lower/upper bounds, sign information, derivatives, tolerance/provenance, and replaceable acceleration caches. The specific arc primitive is a good specialization of that contract, not a proposed universal 3D representation.

For fillets, accurate distances and normals are valuable, but a generic smooth minimum is not a constant-radius rolling-ball CAD fillet. Hard CSG loses exact distance in some regions; nonuniform transforms and warps also lose it. SDFs themselves are nondifferentiable at medial axes and sharp features. Preserve operand/nearest-feature provenance, expose metric quality, and leave room for redistancing or local geometric constructions. Do not promise curvature continuity or constant radius just because an input evaluator returns a scalar called distance.

## Implementation decisions and acceptance gates

The main plan should make these explicit before implementation starts:

1. Authoritative geometry is the canonical approximation, while source geometry remains available. Specify the sum of preparation, fitting and encoding errors and its world-space behavior under transforms.
2. Choose the documented fill rule, duplicate policy, intersecting-network behavior, and supported planarity contract. Run a native Rhino region-construction spike before committing to its APIs.
3. Implement the shared CPU line/arc reference first, including holes, nesting, disconnected islands, negative height and corners. Preserve the 1-Lipschitz modeling contract.
4. Establish certified lines as the unconditional supported fallback for regular positive-weight spans. Gate fitted arcs on a global certificate and independent normal-quality criteria.
5. Add GPU resource transport and compare analytic results across D3D11, Metal and OpenGL 4.1. Validate float32 corner/sign behavior and the encoded profile's topology.
6. Benchmark linear scan, BVH+bands and bounded-cell candidate lists on the same accepted geometry and error target. Record preprocessing time, memory, leaf count, query distribution, frame-time tails and CSG/warp workloads. Do not infer frame rate from Python operation counts.
7. Exercise manual Rhino fixtures for open gaps, duplicates, overlaps, tangencies, tiny holes, tiny/large model scales, large coordinates, save/reopen, duplicate/undo, transforms and cancellation. No unit tests or source comments are requested.
8. Promote advanced source-refinement or interval caches only if measured bottlenecks justify them. Neither arbitrary BRep/mesh import nor fillet implementation is part of this effort.
