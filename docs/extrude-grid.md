# FExtrude viewport grid

The viewport keeps the [certified line and arc fit](extrude-fit-certificate.md). It builds a spatial index from the stored profile, so older chord profiles also use it. The index changes neither the serialized geometry nor the fitting tolerance.

## Which segments can win

For each tile, choose a point w on the segment nearest the tile center. For any fixed point x on another segment, the difference in squared distances at p is affine in p.

    |p - x|² - |p - w|² = |x|² - |w|² - 2 p · (x - w)

If the whole segment is farther than w at every corner, every point x on it loses throughout the convex tile. The builder can drop that segment. This argument requires a single common w across the tile. Comparing each corner to its own closest point would miss segments whose nearest region lies between the corners.

The inner grid keeps its recursive distance bounds and uses this comparison at the leaves. The outer grid normalizes the padded rectangle to a square and projects each exterior query onto its dominant side. Each side has up to 128 sectors and 16 bands spaced uniformly in reciprocal distance. The last band extends to infinity. At its two unbounded corners the builder compares directional projections, bounding each arc by its rectangle in tangent and normal coordinates. A candidate that loses at both finite corners and cannot gain along either outgoing ray loses throughout that tile.

The finite comparisons allow a relative margin of 0.00003 and a squared-distance margin of 0.000002 times the squared grid width along the longer dimension. The directional comparisons use the latter margin. These allowances are empirical. The geometric argument holds in real arithmetic and does not establish bitwise equivalence on every GPU.

The shader reads one cell and evaluates the analytic segments in its list. A contiguous list stores its first index in the cell. Exterior queries have positive sign. The existing parity check resolves ambiguous signs inside the grid. Profiles with fewer than 12 segments or grids reduced below resolution 16 use the full exterior scan. The builder halves resolution on texture budget overflow. The CPU retains its existing exterior tree.

## Rhino measurements

2026-12-13, Windows, Rhino 9, D3D11, RTX 5070 Ti Laptop GPU, Release. The baseline was branch commit `6ecab29`, including the biarc fitter. The [native harness](research/extrude/bvh/native/bench.py) used a 1600 × 900 floating viewport, tolerance 0.00001 times the profile size and fixed extrusion-first order. Each entry is the median wall time per frame in milliseconds across three 100-frame TestMaxSpeed runs after one warm-up run.

| Profile | Segments | Scene | Baseline | Grid |
|---|---:|---|---:|---:|
| blob12 | 236 | Solo | 68.72 | 1.82 |
| blob12 | 236 | With sphere | 54.18 | 1.66 |
| blob40 | 628 | Solo | 241.28 | 2.04 |
| blob40 | 628 | With sphere | 182.78 | 2.08 |
| ring60 | 994 | Solo | 371.04 | 2.66 |
| ring60 | 994 | With sphere | 321.14 | 2.53 |
| ring60 | 994 | Smooth union with sphere | 266.03 | 2.39 |
| native12 | 19 | Solo | 5.27 | 3.00 |
| native12 | 19 | With sphere | 5.46 | 2.99 |

All nine RGB captures matched pixel for pixel. The baseline and grid ran in separate sessions. The baseline launched with the main window hidden and the grid with it visible. Both used the same floating viewport and adapter. A later visible run of the installed build measured 57.53 ms for blob12 with a sphere. The final build measured 1.54 ms for that scene and 2.33 ms for the ring union. These are viewport timings. They exclude command execution, fitting, index construction and initial shader compilation.

For an additional weighted curve, use the blob12 points for a periodic degree-five NURBS. Give control points 0, 3 and 7 weight 1.5 and the rest weight 1, repeating the weights across the seam. Add a concentric radius 0.2 hole and a separate radius 0.4 circle at (2, 0). At height −1 and tolerance 0.00002 Rhino reported 190 segments in three loops, deviation bound 0.00000702 and 1.53 ms per frame.

For scene capacity, a 6 × 6 array of independent copies of the blob12 extrusion at spacing 2.2 and height −1 took 24.40 ms per frame with the whole array in view. The mixed scene used 220 spheres and one extrusion. Changing selection reused the same shader. The [scene layout](viewport-shaders.md) keeps the changing rows separate from the profile atlas. Large profiles still consume atlas space and complex CSG trees still increase compilation and rendering cost.
