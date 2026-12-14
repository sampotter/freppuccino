# FRep Extrude: implementation plan

Plan date: 2026-12-07. Issue: [#65](https://github.com/sampotter/freppuccino/issues/65). Repository at `58f840f`. Nothing in this document is implemented in the plugin. Companion: [geometry and research evidence](extrude-research.md) (profile preparation, certified fitting, literature). GPU proof of concept and raw results: [research/extrude/gpu/](research/extrude/gpu/).

## 1. Decision

Build `FExtrude` on four pieces:

1. **Canonical profile**: a set of closed, consistently oriented loops of line segments and circular arcs (interior on the left), produced on the CPU from the selected curves. NURBS spans are fitted with certified biarcs, with certified lines as the fallback. Details and proofs are in the research document.
2. **Exact evaluator**: target the true Euclidean signed distance to the canonical boundary with a shared line/arc formula. Nearest-feature sign is the fast path; numerically ambiguous ties require a derived error bound and reliable fallback before production.
3. **Candidate grid with BVH fallback**: each grid cell stores every segment that can be nearest anywhere in that cell. Lists cull candidates without changing values. A global boundary BVH supplies exact queries outside the grid and when cell storage is excessive; brute force is the initial reference fallback. The GPU prototype measures an exterior-bound variant, not this complete production baseline.
4. **Scene data texture**: a new per-scene float texture, the first data channel besides the 4 KB uniform block. Profiles live there; uniforms carry only the frame, height and grid header, so drags, height edits and profile edits never recompile a shader.

The same four pieces are the 2D case of what the two later milestones need (section 8).

## 2. Evidence

Measured in WebGL2 through ANGLE/D3D11 on an NVIDIA RTX 5070 Ti Laptop. Each frame raymarches one extrusion with a bounding sphere, up to 256 steps and 4 normal taps at 3840 x 2160. Times are readback-synchronized wall-clock milliseconds per frame, best of 3 batches after warm-up, three-quarter view. They include API/readback overhead and are not GPU-timer-only measurements. ANGLE is a useful experiment, not validation of Rhino's shader compiler/device integration. Grid columns below evaluate exact candidates inside the grid and a continuous bound outside it; this exterior shortcut is held back from the production baseline.

| Profile | Segments | Brute force | Grid/proxy, 64 cells | Grid/proxy, 128 cells | Baked 512² texture | Analytic box |
|---|---:|---:|---:|---:|---:|---:|
| flower12 (12 arcs) | 12 | 2.27 | 0.84 | 0.86 | 0.43 | 0.30 |
| stamp16 (convex + concave arcs) | 32 | 5.13 | 0.90 | 0.88 | 0.41 | 0.26 |
| blob64 (biarc spline + hole) | 96 | 15.8 | 1.08 | 1.08 | 0.42 | 0.29 |
| gear24 (lines + arcs, 7 holes) | 110 | 17.0 | 1.06 | 1.07 | 0.39 | 0.33 |
| gear120 | 482 | 85.7 | 2.46 | 2.05 | 0.40 | 0.31 |
| blob1k (1000 arcs) | 1000 | 241 | 5.51 | 4.05 | 0.45 | 0.29 |
| islands (64 regions, some with holes) | 1366 | 317 | 2.07 | 1.63 | 0.46 | 0.31 |
| star400 (polyline) | 400 | 80.7 | 5.19 | 3.82 | 0.53 | 0.27 |
| polyCircle1k (1000-gon) | 1000 | 202 | 11.1 | 7.61 | 0.43 | 0.26 |

What the numbers say:

- **Spatial culling gives substantial measured speedups.** The prototype achieved roughly 2.7x to 190x over a linear scan across measured cases/views. Local candidate counts matter, but worst-case counts reach the whole profile. `islands` with 1366 segments costs about as much as `gear120` with 482. In the tested islands top view, brute force takes about 900 ms and the grid 4.7 ms. Measure the global-exact baseline separately before promising these ratios.
- **Candidate culling preserves exact geometry in real arithmetic inside the grid.** GPU queries sampled a regular 256-by-256 lattice per profile against float64 distance and independent analytic winding. Maximum unsigned-distance error was approximately 1e-6 of profile size. Sign checks excluded points within 1e-6 of the boundary and found zero mismatches on all 12 profiles. These finite samples do not prove float32 robustness; targeted CPU queries found spike failures. The recorded `maxAbsVsCpuGrid` compares the exact shader with a different capped CPU field on some profiles, so it does not establish exact CPU/GPU parity. Same-data parity exists only for the capped variant: in `bench_final.json` the capped shaders and the CPU evaluator read one grid and differ by at most 7.14e-7 in absolute terms on profiles of size about 2.
- **Baking segments into shader source does not scale.** 110 segments took 2.0 s to compile and 6.7 ms per frame; 482 segments took 35 s and 37.6 ms; 1366 did not finish in 4 minutes ([log](research/extrude/gpu/inline_source_compile.log)). Any profile edit would pay that again.
- **A baked distance texture is fastest but is not CAD geometry.** Bilinear sampling at 512² moves the surface by up to 0.14% of the profile size at corners and overestimates distance by up to 0.15% (unsafe for marching); 2048² (16 MB per profile) still moves it by up to 0.03%. It is kept only as a possible far-field accelerator.
- **Dense polylines are the worst case** (`polyCircle1k`, `star400`): near the medial axis every segment is a candidate, up to all 1000 in one cell. The same circle as two arcs costs under 1 ms. Arc fitting is therefore a performance requirement, not only a smoothness one.
- An optional narrow-band variant (exact near the surface, cell bounds elsewhere) ran 1.1x to 2.9x faster. It is not in the baseline; see section 7.

Not measured: the global-exact fallback baseline, Metal, OpenGL 4.1, integrated GPUs, the real shaderc/SPIRV-Cross path, or scenes combining extrusion with blends and warps. Those are implementation gates. Neither absolute times nor speedup ratios are established for another GPU/backend.

## 3. Mathematics

### 3.1 One formula for lines and arcs

Each segment is stored relative to its midpoint M, with unit travel direction t at M, left normal n, signed curvature κ (0 for a line, positive when the centre is on the left), half chord `hc`, and endpoint height `ye = (1 - cos H) / κ` (0 for a line; H is the half aperture). For a query p let `u = p - M`, `x = u·t`, `y = cross(t, u)`:

```
s    = (κ(x² + y²) - 2y) / (1 + sqrt(max(0, 1 - 2κy + κ²(x² + y²))))
cosH = 1 - κ ye
if cosH |x| > hc (1 - κ y):                    endpoint region
    v  = (|x| - hc, y - ye);  d² = v·v
    sign = corner flag if set, else side of the end tangent: cosH v.y - κ hc v.x > 0 means inside
else:                                           d² = s²;  sign = sign(s)
```

`s` is the signed distance to the full circle or line, negative on the left. It is algebraically equal to `sign(kappa) * (|p - c| - r)` for nonzero curvature. Rationalization avoids the near-flat centre/radius subtraction, but does not eliminate every source of floating-point error ; the formula tends to `-y` as κ tends to 0. The first PoC stored arcs by centre and radius and lost three digits on near-flat arcs (error 5e-4 of the profile size); this form substantially reduced the measured error; the independent GPU/reference maximum is approximately 1e-6 of profile size. The wedge test is Inigo Quilez's arc test rewritten in the same variables.

Eight floats per segment: `M.xy, t.xy, κ, hc, ye, flags`. Split every arc into sweeps at most pi before applying this finite-arc test; full circles use two semicircles. For small H, compute `ye = 2*sin(H/2)^2 / kappa` to avoid cancellation in `1-cos(H)`, with an explicit line case.

### 3.2 Sign from the nearest feature

Claim: for a regular region whose boundary is oriented with the interior on the left, the sign at p is decided by any nearest boundary point x. The open segment from p to x contains no boundary, so p has the same status as points next to x in direction p - x.

- If x is interior to a segment, p - x is normal to it and the status is `sign(s)`.
- If x is a vertex with incoming tangent t0 and outgoing t1, then p - x lies in the cone `w·t0 >= 0, w·t1 <= 0`. For a left turn that cone lies in the exterior wedge, for a right turn in the interior wedge.

Implementation rule, including the float32 lesson from the PoC:

- Turns up to 60 degrees carry no flag. In the endpoint region the sign is the side of the tangent line at that endpoint. This is correct for every cone point when the turn is at most 90 degrees, in real arithmetic; near-tie behavior in float32 still requires the ambiguity gate below.
- Turns sharper than 60 degrees carry a flag per endpoint: +1 (outside) for a left turn, -1 for a right turn. Both incident segments share the flag; this handles an exact shared-vertex tie, but not every rounded tie between different closest points.

An earlier rule that flagged every corner produced 3 wrong signs in 60,000 samples on the 1000-gon, at shallow corners where the endpoint candidate tied with its neighbour within float32 rounding. The rule above produced none in 200,000 near-boundary samples on each of 11 profiles. The remaining failures (6 in 200,000) were on a deliberately degenerate star with 170-degree spikes, within 6e-6 of the profile size from a sharp tip. Whether that local feature can be represented within the requested tolerance needs a separate conditioning analysis. These failures are evidence for the numerical robustness gate, not a validated blanket rejection rule.

The nearest-feature argument holds in real arithmetic for regular oriented boundaries. The 60-degree threshold is a useful empirical float32 mitigation, not a rounding proof. Production must derive encoding, distance-comparison and feature-classification error bounds. For ambiguous nearest candidates, inspect adjacent features consistently and use an independent analytic crossing fallback on both CPU and GPU if the fast sign remains uncertain; preferring an interior projection alone is not a demonstrated general solution. Canonical shared vertices and arc endpoints must agree after encoding. Refine/recenter/split or diagnose features with insufficient representable clearance. Do not label the six spike failures unresolvable solely from this experiment; the local clearance/error analysis must establish that.

### 3.3 Candidate grid

For a cell with centre c and half diagonal ρ, a segment can be nearest somewhere in the cell only if `dist(c, segment) <= dmin(c) + 2ρ` (two triangle inequalities). The builder descends a quadtree two levels below the cell size and unions the survivors, which tightens the lists at no shader cost. It inflates the limit by a float32 allowance; the production builder must run in doubles and use a derived bound in place of the PoC's empirical 1e-7.

Mean list length with 128 cells on the longer side: 1.4 to 3.6 for the mixed line and arc profiles, 7.5 for `gear120`, 13 for `blob1k`, 30 for the 1000-gon. No cap: a cap would replace exact values with bounds.

Layout in the texture: one texel per cell `(list start, count)`, then two texels per copied segment entry. In the capped experiment, copied entries measured 15 to 70% faster than index lists at additional memory cost; remeasure this tradeoff for uncapped/global-exact evaluation. Exact copied storage reaches 15.29 MB at 128 cells for the 1000-gon, while indexed storage is 2.25 MB. Initial policy: `clamp(8 sqrt(N), 32, 128)` cells on the longer side, lower resolution to meet a 4 MB profile budget, then use index lists or BVH fallback. Also enforce a whole-scene budget; unlimited per-profile allocations do not scale.

### 3.4 Outside the grid

The grid covers the tight bounding box grown by a pad P (25% of the profile size by default). For p outside that box G, with q the nearest point of G,

```
f(p) = sqrt(|p - q|² + d(q)²)
```

is a lower bound on the true distance (G is convex and contains the profile), equals d on the boundary of G, and is 1-Lipschitz. The field therefore has no seam, which matters because smooth unions and offsets above the extrusion would turn a jump into a false surface (research document, section "Sign and acceleration obligations"). Measured: no violation in 20,000 exterior samples per profile; the sampled ratio approaches sqrt(2). In real arithmetic, the upper ratio sqrt(2) also follows from `trueDistance <= |p-q| + d(q)` and Cauchy-Schwarz.

Baseline contract: **exact Euclidean distance to the canonical profile everywhere, within the declared numerical error**, using a global boundary BVH outside the grid or for overloaded cells. Pad size then affects performance, not geometry, and need not change with blend/offset sliders. The continuous proxy above is optional: two offsets already compose additively, and nested blends, placements and nonlinear warps require complete path/region analysis. A bound on warp stretch alone does not establish the needed influence region. Until that proof exists, do not feed the exterior proxy as a modeling value into arbitrary operators. Rebenchmark the global-exact baseline.

### 3.5 Extrusion

With `w = |z| - h` in the local frame (origin at mid-height):

```
D = min(max(d, w), 0) + length(max((d, w), 0))
```

This is the exact distance to the prism when d is exact. As with every other primitive, a non-rigid `SDF.Linear` map multiplies the value by `σ_min`, which keeps it 1-Lipschitz but not exact.

## 4. Architecture

### 4.1 Scene data texture (new)

One RGBA32F 2D texture per scene, 1024 texels wide, read with `texelFetch(sceneData, ivec2(i & 1023, i >> 10), 0)`. No filtering. Verify format support, indexing and resource bindings on D3D11, Metal and OpenGL 4.1; equivalent behavior is a gate, not an assumed result.

- `ShaderSource` declares `layout(set = 0, binding = 1) uniform sampler2D sceneData;` only when the scene has an extrusion, so existing scenes compile to the same shaders as today.
- `IGpuBackend.Draw` gains an optional `SceneData(float[] Texels, int Height, long Version)`. Backends upload when `Version` changes, never per frame.
- D3D11: `Texture2D` + SRV bound in `Bind()`. Every pass that binds the scene constant buffer must bind it too: the swapped draw, the occlusion G-buffer pass and the outline pass. Manual state mode must save and restore the pixel-shader SRV slot.
- Metal: `MTLTexture` via `setFragmentTexture:atIndex:` on a high index, and a matching `spvc_compiler_msl_add_resource_binding` (the struct in `ShaderCompiler` already has the texture and sampler fields).
- OpenGL: a texture unit saved and restored like the uniform buffer binding; the sampler uniform is set once per program.
- `FrepSceneData` carries the texel array and version. Each extrusion owns a contiguous block; its base offset is a uniform. Store BVH nodes and any sign-fallback index in the same resource with a versioned header. Check device maximum texture dimensions, exact float index range (integers below 2^24), allocation overflow and device loss. Resource identity includes the document/scene as well as version; dispose/recreate on document/device lifecycle events and publish geometry, uniforms and texture updates atomically.

### 4.2 Primitive

- `SdKind.Extrude`, with `SdPrimitive.Profile` (as `Fn` is for `User`). `Rows` = 4 affine rows + 3: `(grid min.xy, 1/cell, cell)`, `(nx, ny, texel base, half height)`, `(bbox min.xy, bbox max.xy)`.
- Frame: profile in frame X/Y, extrusion along Z = X x Y, origin at mid-height. A negative height flips the half-space at creation and is then stored as positive.
- `FrepShaderGen.Term` emits `sdExtrude(q, rows) * σ_min`. `Layout` gets an `E` entry. The texture content is not part of the shader cache key.
- `Meshing/FrepField.cs`: `FieldKind.Extrude` holding the canonical segments, grid and global BVH in doubles. Keep the mathematical evaluator and ambiguity policy aligned with the GPU, and explicitly bound differences from float32 encoding. `Bounds`, `PrimRadius` and `HeuristicBound` use the profile box and height.
- Transforms follow `User`: rigid moves update the frame; anything else goes to `SDF.Linear`. Uniform scale could be absorbed into the profile later.

### 4.3 Persistence and the Rhino object

- The Rhino object is a real Brep built from the canonical loops (planar caps and walls), so wires, snaps, selection and `ControlOutlines` work unchanged.
- User text keeps the small values: `SDF.Type = sdExtrude`, frame, height, tolerance, a profile hash.
- The canonical loops and the source curves go into `Attributes.UserDictionary` as binary. A 1000-segment profile would be about 100 KB as user text and would flood Rhino's attribute panel. `Attributes.Duplicate()` is what `FrepDuplicate` and the AI tools already use, so the dictionary should travel with copies; that is a gate, not an assumption.
- The grid/BVH are caches keyed by profile hash, encoding version and tolerance, rebuilt on load. Preserve source snapshots and parameter-interval provenance. Initial conversion does not establish live history linkage to the selected originals; explicit profile replacement rebuilds a complete snapshot, while height and rigid-placement edits reuse it. Cancellation or failed preparation leaves the prior object intact; commit the replacement in one undo record.

### 4.4 Command

`FExtrude`: select curves (preselection allowed); options `Height` (typed or picked), `BothSides`, `Tolerance` (default: document absolute tolerance), `DeleteInput`. Pipeline: planarity check, region construction with the even-odd rule, canonical loops, fitting, topology validation, grid build, add object. Every refusal names the offending curve or location. The preparation steps and their proofs are specified in the research document, sections "Turning unordered curves into a region" and "Certified approximation".

Also needed: side panel entry and inspector (height slider is a uniform), toolbar icon, AI tool entry, README command list.

## 5. Builder

C#, doubles, no Rhino dependency below the fitting step so the mesher can share it.

1. Pack segments (section 3.1), compute corner flags from adjacent tangents.
2. Merge runs of collinear lines and co-circular arcs within tolerance. Collinear merging alone cannot simplify a many-sided polygon approximating a circle. Optional line-run-to-arc fitting must have its own global position, normal and topology certificate and preserve intentional corners.
3. Choose resolution/pad, build lists and a global boundary BVH, then write texels. Retain a checked overflow path and cancellation.
4. Target: under 50 ms for 1000 segments. The unoptimized JavaScript PoC takes 15 to 230 ms at 64 cells and 50 to 500 ms at 128.

## 6. Phases and gates

**Gate 0, three spikes before any feature work**

- Data texture drawn on Rhino's device on D3D11, Metal and OpenGL 4.1 with no state leak (selected wires, gumball and the occlusion and outline passes still correct).
- `Curve.CreateBooleanRegions` behaviour on nested holes, duplicates, tangencies and overlaps in Rhino 8 and 9.
- `UserDictionary` survives save and reopen, copy and paste, Alt-drag, undo and `SdfTransformWatcher`.

**Phase 1: evaluator.** Texture channel, primitive, CPU/GPU field, mesher, global exact fallback and ambiguous-sign handling. A developer-only path initially accepts lines/arcs. Exit: compare identical evaluators/encoded geometry on CPU and GPU, separately accounting for source-to-encoding error. Include cell borders, vertices, tangencies, medial-axis ties and known spikes. Error must fit document/model tolerance, not merely a fixed fraction of profile size; verify sign outside the derived uncertainty band. Viewport and FrepMesh must agree. Traversal/allocation limits must fall back or fail explicitly, never truncate the field.

**Phase 2: command.** Region construction, native lines and arcs, certified biarc fitting with certified line fallback, carrier Brep, persistence, transforms, panel. Exit: the manual fixtures listed in the research document, item 7 of its acceptance gates.

**Phase 3: performance.** Resolution policy, profile/scene memory budgets, index-list/BVH fallback and merge pass. Proposed target to validate: a 500-segment arc profile within 4 ms at 4K on the reference GPU. Record median/tail frame times, preprocessing time, memory, field-query counts and march-step tails. Compare accelerators on identical geometry and numerical tolerances, including smooth unions, cumulative offsets, nonuniform placement and twist. A box is only a cost-floor reference, not a step-count correctness baseline. No shader compile on height changes, drag or profile data edits when scene structure is unchanged. Rebenchmark after robust sign and global exact fallback are included.

**Phase 4, optional.** Evaluate section 7 accelerations if profiling justifies them. Revolve, arbitrary BRep/mesh import and fillet implementation remain outside this effort.

## 7. Accelerations held back

Each of these changes values away from the surface, so each needs an analysis of how far above the primitive those values can reach before it is switched on.

- **Narrow band**: cells farther than a band from the boundary return `sign(D)(|D| - |p - c|)`. Measured 1.1x to 2.9x. Discontinuous at cell borders, so it is only valid when the band exceeds the reach of every operator above the extrusion.
- **Early exit above and below the caps**, and a bounding-box test before the texture read.
- **Direction-aware steps**: along a ray with direction `rd`, the profile distance changes at most `|rd.xy|` per unit, so the safe step for the walls is `d / |rd.xy|`. Top-down views of profiles with narrow gaps, where rays creep between walls (4.7 ms for `islands` against 2.1 ms in the three-quarter view), would benefit most. It requires step bounds to flow through the CSG tree (Galin et al., Segment Tracing, 2020).
- **Interval atlas** as described in the research document.

## 8. Fit with the roadmap

**BRep or mesh to FRep.** The 3D analogue has the same parts: a set of analytic faces or triangles; a sparse grid of candidate lists for exact distance near the surface; sign from the nearest feature using face normals, edge convexity and angle-weighted vertex normals ([Baerentzen and Aanaes, 2005](https://www2.imm.dtu.dk/pubdb/edoc/imm3578.pdf)), for suitable closed oriented manifold meshes; this must not be generalized to defective meshes or arbitrary BReps without additional classification; a global exact fallback or separately justified conservative accelerator elsewhere; all stored in the scene data texture. Phase 1 builds the texture channel, the candidate-list builder and the shared CPU and GPU evaluation contract that this will reuse. The 3D grid has to be sparse, and trimmed NURBS faces need their own distance treatment; both are outside this effort.

**Fillets.** Exact distances, normals and feature provenance are useful prerequisites. Local offsets of individual line/arc pieces remain line/arc pieces, but global offsets require trimming and topology resolution. Where the side SDF is smooth, sufficiently far from profile corners/medial axes, and both profile clearance and extrusion height accommodate radius r, the rounded product formula can create a local circular cap round. This does not establish a general selected-edge fillet for arbitrary profiles. Erosion followed by dilation can remove thin features or change other corners and may need redistancing. Hard CSG, nonuniform affine placement and warps also lose metric accuracy. A smooth minimum is not a constant-radius rolling-ball fillet; retain that as a separate future design.

## 9. Open decisions

1. **Biarc optimization gate.** Include certified biarcs in Phase 2 with certified lines as fallback; both authors agree after cross-review. Native arcs/circles stay exact from the beginning, so they never require hundreds of fallback chords. General NURBS need positional, normal and topology checks. If biarc certification is delayed, evaluate the fallback against acceptance criteria before shipping; never truncate geometry to a segment limit.
2. **Where the canonical profile is stored**: `UserDictionary` (recommended) or user text.
3. **Fill rule**: use even-odd by default, independent of source direction. Intersecting contours therefore use XOR; a union mode can be a distinct later option. Unordered branching networks require region selection or an explicit ambiguity diagnostic. The native region-construction spike must preserve this contract rather than union all returned faces.
4. **Pad P**: begin at 25% as a performance heuristic and tune against global BVH query cost. Correctness must not depend on pad size or a maximum ancestor operator radius.
5. **Outside the grid**: exact fallback is the baseline decision. The measured continuous bound may be enabled later only with proven operator reach or whole-expression interval reasoning.

## 10. Reproducing the measurements

From `docs/research/extrude/gpu/`, with Node 22, Chrome and Git Bash on Windows. The scripts respectively collect candidate statistics, baked-field errors, uncapped-grid/reference checks, and headless ANGLE/D3D11 timings:

```
node exp1_grid.mjs
node exp3_baked.mjs
node exp4_exact.mjs
bash run.sh out.json "w=3840&h=2160&inline=0&exact=1" 540
```

`profile.mjs` holds the profile generators, the segment encoding, the grid builder and the CPU evaluator. `bench.html` holds the GLSL. Results quoted above are in `bench_final.json`, `bench_exact.json`, `exp*_results.json` and `inline_source_compile.log`.
