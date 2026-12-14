# FExtrude hierarchy (change A): native outcome

Date: 2026-12-09. This records what happened to change A of [extrude-performance-spec.md](extrude-performance-spec.md) on the plugin. **GPU A is disabled.** The branch renders extrusions with the 0.3.0 shader library (aa09840). The builder still constructs the hierarchy and the CPU evaluator uses it, but the shader never reads it. Change B (certified biarcs, [extrude-fit-certificate.md](extrude-fit-certificate.md)) is implemented on the local branch and keeps its own disclosed performance exceptions; it has not been published as a release. GPU A is an unmet part of the implementation spec, not part of an accepted A+B result.

All timings: Rhino 9, D3D11, RTX 5070 Ti laptop GPU, 1600x900 pinned floating viewport, `TestMaxSpeed` (100 frames), one warm-up run, then the median of three timed runs, reported as ms per frame. The harness is `docs/research/extrude/bvh/native/` (`bench.py`, `diag.py`, `run_native.ps1`). Results are in `results/<label>/`, and generated shaders are in `dxbc/`.

## 1. Summary

- The spec's A (binary tree, one shared far call site, `precise` far path) was 51% to 56% slower than the 0.3.0 library. Building the candidate C# with the 0.3.0 library gives the baseline time, so the regression is entirely in the shader.
- The PoC loop shape did not establish a native performance win. In the later fixed-order brackets, the blocked scan and its explicit `fma` / `precise` variants showed no consistent win over the branch's baseline shader.
- Work counters show the tree does cut far-field segment evaluations by 5x to 37x. Frame time does not follow those counts.
- The inspected full-scene blocked shader has no multiply-add instructions in the extrusion path, and temporaries rise from 24 to 35. Explicit `fma` restores many multiply-add instructions; control-only precision coverage still needs a separate audit (section 6).
- The blocked and fma variants do not meet the certification requirement of a single shared far call site (section 6). Their images are diagnostic, not certified.

## 2. Measurement hazards found during the work

- **Primitive order.** `FrepScene` collects primitives with `OrderBy(o => o.Id)` (`Scene/FrepScene.cs`), so in a scene with an extrusion and a sphere, the random object Guids decide which comes first. Different orders generate different shader programs. Single-object `_a` scenes are unaffected. Timings of `_b`/`_c` scenes taken before the fix (all of sections 3 and 4) may compare different programs across runs, and that is a likely cause of the ring60_c counter drift between `diag_v2` and `diag_t1`. The harness now rebuilds a scene until the extrusion sorts first (`Guid.CompareTo`), fails if creation fails or 64 attempts miss, resets the CSG tree on clear, and records `primitive_kinds`, `ids`, the CSG node list, and the full fragment source (`<scene>.frag`). Product behaviour is unchanged.
- **Diagnostic capture.** The counter build writes the selector number into the bottom pixel row, and `diag.py` keeps recapturing until the row matches. The first counter run without this captured one stale frame (blob12_a parity showed the previous selector). Counters are summed only over pixels whose calibration value is exact. That excludes the viewport title block and the stamp row: 1,436,992 of 1,440,000 pixels. Totals are for those pixels, not the whole viewport.
- **Cache key.** The shader source cache did not include the diagnostic selector, so every selector compiled the same program until `DiagCounter` was added to the key (diagnostic builds only).
- **Drift.** Brackets of the same program in separate Rhino sessions drifted by up to 11% (ring60_c: 249.6 and 277.7 ms). Cross-program differences within the surrounding HEAD range do not establish an improvement. The runtime on/off comparisons run within one Rhino session, but also show drift.

## 3. Timings before the order fix (not fixed-order)

Spec A against the pre-A library (`results/v2_*`, committed in 79b6eac; native12_c is a two-object scene, so it is order-confounded):

| ms/frame | 0.3.0 library (a6224ac) | candidate C#, 0.3.0 library | separate tree loop | spec A |
|---|---|---|---|---|
| blob12_a | 280 | 282 | 341 | 436 |
| ring60_a | 941 | 941 | 1042 | 1417 |
| native12_c | 3.6 | 3.6 | 4.7 | 5.5 |

PoC loop shape (`results/v3_*`; pre-A was run before and after, with drift of 5% or less):

| ms/frame | pre-A | poc (`precise`) | poc without `precise` | pre-A again |
|---|---|---|---|---|
| blob12_a | 282 | 341 | 300 | 290 |
| blob12_b | 234 | 270 | 217 | 244 |
| ring60_a | 884 | 1077 | 973 | 883 |
| ring60_c | 596 | 770 | 562 | 603 |
| native12_c | 3.53 | 4.43 | 3.34 | 3.51 |

The variant without `precise` gives up the bound's arithmetic contract, so it only measures what `precise` costs.

## 4. Counters

The counter build (`variants/mk_diag.py` applied to the poc source) counts, per pixel: segment calls (all; far; grid; inside the march loop), node visits, parity scans, and march steps. It also records the march hit flag. Selectors 10 and up force `nodeCount = 0` at compile time. Selectors 100 and up switch the same compiled program to `nodeCount = 0` at run time (`FrepShaderGen.DisableTree`).

The run-time switch was verified on the GPU (`diag_t1`). It keeps the same program hash and gives zero node visits, and its segment counts equal the compile-time switch exactly.

Matched pair `diag_t1` / `diag_b1` (same session conditions), per hit / miss pixel:

| | blob12_b | ring60_c |
|---|---|---|
| binary tree: far segment calls | 349 / 183 | 897 / 251 |
| binary tree: node visits | 599 / 271 | 1305 / 409 |
| blocks of 32: far segment calls | 839 / 367 | 1216 / 466 |
| blocks of 32: box tests | 240 / 103 | 623 / 293 |
| no tree: far segment calls | 7667 / 3276 | 19765 / 9299 |
| march steps (all variants) | 7.3 / 4.2 | 7.6 / 4.5 |

Grid calls and march steps are identical with the tree on and off. Parity scans are zero.

Same compiled program, tree switched at run time (blob12_b, one session each, not fixed-order):

| ms/frame | on (initial) | off | on | off |
|---|---|---|---|---|
| poc | 271 | 277 | 248 | 268 |
| blocks | 241 | 268 | 255 | 303 |

The counters are event counts, not equal-cost work. In poc, cutting far work by about 7x moves frame time by 5% to 10%.

Two further tests were not fixed-order:

- **Ablations** (`abl_*`, a different renderer because the image changes; no counters): the far field evaluates only the seed segment, and also only one segment per grid cell. They leave blob12_b at 126 ms against 236 ms for pre-A, and native12_b at 3 ms. They cannot quantify any residual cost.
- **Doubling** (`dup_*`, B profiles): the far loop or the grid loop runs a second time in reverse. Since `profileSeg` only takes minimums, the PNGs are byte-identical. Doubling the far loop adds 29% to 43% in these runs, and doubling the grid loop adds nothing. These are comparisons between different compiled programs with the primitive-order confounder above. They do not isolate the original loop's cost or bound what removing or replacing it would save.

## 5. Fixed-order brackets (B profiles)

HEAD is the branch's baseline shader. Each bracket uses consecutive fresh Rhino sessions for HEAD, the variant, and HEAD again. The two HEAD fragments are byte-identical, the order is Extrude then Sphere, and every variant run carries the run-time switch.

| ms/frame | HEAD | variant: on, off, on, off | HEAD again |
|---|---|---|---|
| blocks of 32, blob12_b (`hb_*`) | 57.1 | 55.6, 63.0, 55.1, 65.2 | 54.5 |
| blocks of 32, ring60_c (`hb_*`) | 248.4 | 308.4, 356.6, 296.9, 342.9 | 271.3 |
| blocks + `fma`, ring60_c (`fma_*`) | 249.6 | 277.5, 325.4, 259.0, 284.6 | 277.7 |
| blocks + `fma` + explicit `precise`, ring60_c (`fmap_*`) | 282.7 | 279.1, 328.0, 258.0, 287.5 | 270.7 |

- **Within one program**, the tree is faster than the full loop in every pair, by 3% to 21%.
- **Against HEAD:**
  - blocks are level on blob12_b and 10% to 24% slower on ring60_c;
  - blocks + `fma` fall inside the HEAD bracket;
  - with explicit `precise`, the on runs span 258–279 against HEAD's 271–283. One run is below the bracket, so there is no consistent measured win.
- The block PNGs differ from HEAD's by ±1 in one channel on 477 (blob12_b) and 648 (ring60_c) pixels. That is unexplained. These variants have no reviewed exactness guarantee (section 6).

## 6. Generated code

`dxbc/probe` compiles either the extrusion library with a trivial `main` (`lib_*`) or a saved full scene fragment (`scene_*`, inputs in `results/*/ring60_c.frag`). It uses the plugin's path: shaderc, then SPIRV-Cross HLSL SM 5.0, then `D3DCompile` `ps_5_0` with `D3DCOMPILE_OPTIMIZATION_LEVEL3`, the same flags as `D3D11Native.Compile`. Each run writes GLSL (library only), HLSL and the disassembly.

| ring60_c scene | temps | slots | `mad` | precise-tagged |
|---|---|---|---|---|
| HEAD | 24 | 1002 | 107 | none |
| blocks | 35 | 1674 | 5 (unmarked, outside the extrusion path) | every extrusion-path op |
| blocks + `fma` | 35 | 1629 | 103 precise, 5 unmarked | every extrusion-path op |
| blocks + `fma` + explicit `precise` | 35 | 1624 | 115 precise, 5 unmarked | every extrusion-path op |

- **Propagation from `bound`.** `precise` on `bound = min(pos, neg) * sigma` reaches the distance arithmetic feeding `pos` and `neg`, but does not cover every control-only intermediate (next point). In the library build without `fma` there is no `mad` left at all.
- **What propagation misses.** It does not reach values that only steer control flow. In `lib_blkfma`, `floor(b.w / 3.0)` on the sign path is compiled as a multiply by 0.333333, tagged precise but not an exact division. Explicit `precise` declarations in `profileSeg` (`lib_blkfmap`) turn it back into `div`, and keep 33 `fma` as `mad` instead of 21.
- **Per-site lowering.** Even with explicit `precise`, the same `fma` is lowered differently at different inlined call sites (`cosH` is `mul`+`add` at the first `profileSeg` site and `mad` at later ones). The spec's bitwise argument that the accelerated loop and the full loop agree ([extrude-pruning-bound.md](extrude-pruning-bound.md) section 7) needs both to run the same code.
  - The spec A shader had one shared far call site.
  - The poc and block variants call `profileSeg` at the seed, in the traversal, and in the fallback loop.
- **Slot growth.** It comes mostly from those duplicated inlined sites. Static size does not by itself assign runtime cost.

## 7. What a further attempt would need

- One shared far-field `profileSeg` call site, or a direct check of per-site arithmetic plus run-time on/off equality of values and signs.
- Explicit `precise` on every `profileSeg` intermediate, including the sign and branch values, with `fma` only where the derivation permits it.
- Fixed-order brackets against the branch's baseline shader. Any candidate's on/off comparison should be done inside one program with the run-time switch.
- A demonstrated improvement in full-frame time against the baseline. Program size and temporary counts are diagnostic evidence, not acceptance limits: a larger program could still be faster. The tested variants did not establish that improvement.
