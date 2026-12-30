using Freppuccino.Gpu;
using System.Drawing;
using System.Text;
using Freppuccino.Csg;
using Freppuccino.Meshing;
using Freppuccino.Scene;
using Freppuccino.Sdf;
using Freppuccino.UserFn;
using Rhino.Display;
using Rhino.Geometry;

namespace Freppuccino.Shaders;

/// Runtime-generated SDF scene from the CSG DAG, raymarched on a fullscreen triangle.
/// map(): emitted lazily from the roots. A value = (operand, point context): context 0 is p; each warp node opens a new context
/// (its warped point) for its subtree, so a subtree shared by different warps is emitted once per context, else once.
/// Root = hard min over parentless prims/nodes. Missing leaves (hidden prims or nodes/deleted/over budget) are dropped at
/// codegen: union skips them, intersect becomes empty, difference with missing base becomes empty, warp of a missing child
/// becomes empty. A warp whose line/box is gone passes its child through unwarped.
/// sceneColor(): the same DAG over vec4(rgb, d), evaluated once at the hit point. Union/intersect blend operand colors with
/// the smin/smax weight (a smooth union's fillet fades between them); difference keeps the base's color; warps keep the child's.
public static class FrepShaderGen
{
    const int HeaderRows = 9; // ..., bound, zebraCfg, selColor

    /// Rows of root "selected" flags at the end of the data (24 exact bits per float, 96 per row), sized from the
    /// actual root count at compile time, so every root has a flag however roots share primitives.
    static int SelRows(int roots) => (roots + 95) / 96;
    /// Selection band width, screen pixels.
    public const double SelectionBandPx = 2.0;
    const int MaxDataRows = Uniforms.MaxBytes / 16 - HeaderRows;

    /// Sphere: 1 row (xyz center, w s). Ellipsoid: 3 rows (origin, unit X, unit Y; Z = X × Y).
    /// Every other kind: 4 rows. The fourth is the third row of A⁻¹ and σ_min(A), so a sheared or off-axis-scaled
    /// primitive (SDF.Linear.*) still raymarches. Rigid primitives pass the frame axes and σ_min = 1, which is the old toLocal.
    /// User (FFunction): the 4 box rows (b in .w) + ceil((1 + params) / 4) rows: L, then param values in declaration order.
    public static int Rows(SdPrimitive p) => p.Kind switch
    {
        SdKind.Sphere => 1,
        SdKind.Ellipsoid => 3,
        SdKind.User => 4 + (UserData(p).Length + 3) / 4,
        SdKind.Brep or SdKind.Mesh => 5,
        SdKind.Extrude => 7,
        _ => 4,
    };

    /// FFunction data rows' payload: L, then each param value (declared default if missing).
    static double[] UserData(SdPrimitive p)
    {
        var fn = p.Fn;
        var prms = fn?.Program?.Params ?? [];
        var data = new double[1 + prms.Length];
        data[0] = fn?.L ?? 1;
        for (int i = 0; i < prms.Length; i++) data[1 + i] = i < fn!.Values.Length ? fn.Values[i] : prms[i].Default;
        return data;
    }

    /// GLSL name of a compiled FFunction (one definition per distinct program).
    static string UserFnName(UserFnProgram program) => "ufn_" + program.Hash;
    /// Twist: (start, rate), (dir, extent). Bend: (start, length), (dir, angle), (bend normal, min radius). Repeat: see WarpUniforms.
    static int WarpRows(FrepOp op) => op switch { FrepOp.Twist => 2, FrepOp.Bend => 3, FrepOp.Repeat => 6, _ => 0 };
    static int KRows(int nodes) => (nodes + 3) / 4;
    /// Rows holding the colors of <paramref name="prims"/> primitives (one packed 0xRRGGBB float each, 4 per row).
    public static int ColorRows(int prims) => (prims + 3) / 4;
    static IEnumerable<FrepNode> MatrixNodes(FrepTree tree) =>
        tree.Nodes.Where(n => !n.Hidden && n.HasMatrix && Placement.TryRows(n.M, out _));

    /// 0xRRGGBB as a float: exact, since float32 holds every integer below 2^24. Unpacked by unpackColor() in the shader.
    static double PackColor(Color c) => (c.R << 16) | (c.G << 8) | c.B;

    /// Shapes are drawn this many screen pixels inside their true outline, so Rhino's wireframe edges show around them.
    /// A uniform, so changing it never recompiles.
    public const double SilhouetteInsetPx = 1.0;

    static readonly Dictionary<string, ShaderSource> cache = [];

    /// GLSL call evaluating one primitive whose rows start at <paramref name="row"/> at point <paramref name="p"/>.
    static string Term(SdPrimitive prim, int row, string p, bool batch = false, string? fillet = null)
    {
        var kind = prim.Kind;
        string At(int i) => batch ? $"sceneRow(baseRow + {i})" : $"sceneRow({row + i})";
        string o = At(0), x = At(1), y = At(2);
        if (kind == SdKind.Sphere) return $"sdSphere({p}, {o})";
        if (kind == SdKind.Ellipsoid)
            return $"sdEllipsoid(toLocal({p}, {o}, {x}, {y}), vec3({o}.w, {x}.w, {y}.w))";
        // z.xyz = third row of A⁻¹, z.w = σ_min(A). Distance times σ_min stays Lipschitz 1 in world space.
        string z = At(3);
        string q = batch && kind == SdKind.Extrude ? "localPoint" : $"toLocalAffine({p}, {o}, {x}, {y}, {z})";
        string sd = kind switch
        {
            SdKind.Box => $"sdBox({q}, vec3({o}.w, {x}.w, {y}.w))",
            SdKind.Torus => $"sdTorus({q}, vec2({o}.w, {x}.w))",
            SdKind.Cylinder => $"sdCappedCylinder({q}, {o}.w, {x}.w)",
            SdKind.Cone => $"sdCappedCone({q}, {o}.w, {x}.w, {y}.w)",
            SdKind.Pyramid => $"sdPyramidScaled({q}, {o}.w, {x}.w)",
            SdKind.User => UserTerm(prim, row + 4, q, $"vec3({o}.w, {x}.w, {y}.w)"),
            SdKind.Brep or SdKind.Mesh => $"sdBrep({q}, {At(4)}, {o}.w)",
            SdKind.Extrude => $"sdExtrude({q}, {o}.w, {At(4)}, {At(5)}, {At(6)})",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        if (fillet != null)
            sd = kind switch
            {
                SdKind.Box => $"filletBox({q}, vec3({o}.w, {x}.w, {y}.w), {fillet})",
                SdKind.Cylinder => $"filletRim({q}, {o}.w, {x}.w, {x}.w, {sd}, {fillet})",
                SdKind.Cone => $"filletRim({q}, {o}.w, {x}.w, {y}.w, {sd}, {fillet})",
                SdKind.Extrude => $"filletLocal({q}, filletRound(sdProfile(({q}).xy, {At(4)}, {At(5)}, {At(6)}), abs(({q}).z) - {o}.w, min({o}.w, filletCap({q}, ({q}).z, {fillet}))), {fillet})",
                _ => $"filletLocal({q}, {sd}, {fillet})",
            };
        return $"({sd}) * {z}.w";
    }

    /// max(f(q) / L, sdBox(q, b)): the box always clips. Data rows from <paramref name="row"/>: .x = L, then params.
    static string UserTerm(SdPrimitive prim, int row, string q, string b)
    {
        var program = prim.Fn?.Program ?? throw new ArgumentException("FFunction without a compiled program", nameof(prim));
        string Slot(int i) => $"sceneRow({row + i / 4}).{"xyzw"[i % 4]}";
        var args = string.Concat(Enumerable.Range(1, program.Params.Length).Select(i => ", " + Slot(i)));
        return $"max({UserFnName(program)}({q}{args}) / {Slot(0)}, sdBox({q}, {b}))";
    }

    /// Per-prim row shapes + warp ops + k count. Two programs with equal Layout read the same uniform bytes the same way
    /// (ShaderConduit falls back to the last good program only then).
    /// Also node-transform rows and root-flag rows, which follow the k's.
    static string Layout(IReadOnlyList<SdPrimitive> prims, IEnumerable<FrepOp> warps, int ks, int matrices, int roots) =>
        string.Join(",", prims.Select(p => p.Kind == SdKind.User ? $"U{Rows(p)}" : p.Kind.ToString())) + "|" +
        string.Join(",", warps) + "|" + ks + "|M" + matrices + "|R" + SelRows(roots);

    const string Vertex = """
        #version 450
        layout(location = 0) out vec2 vNdc;
        void main()
        {
            vec2 p = vec2(gl_VertexIndex == 1 ? 3.0 : -1.0, gl_VertexIndex == 2 ? 3.0 : -1.0);
            vNdc = p;
            gl_Position = vec4(p, 0.0, 1.0);
        }
        """;

    /// <paramref name="ids"/> parallel to <paramref name="prims"/>.
    /// <paramref name="liveWarps"/>: warp node ids whose reference geometry resolved. Returns Program = null if the root is empty;
    /// Ks (k slot order) and Warps (warp row order) for <see cref="SceneUniforms"/>.
    /// Roots: the non-empty roots in map() order (selection flags follow it).
    public static (ShaderSource? Program, List<double> Ks, List<int> Warps, List<FrepOperand> Roots) Compile(
        IReadOnlyList<SdPrimitive> prims, IReadOnlyList<Guid> ids, FrepTree tree, IReadOnlySet<int> liveWarps)
    {
        var index = new Dictionary<Guid, int>();
        var primRow = new int[prims.Count];
        int row = 0;
        for (int i = 0; i < prims.Count; i++)
        {
            index[ids[i]] = i;
            primRow[i] = row;
            row += Rows(prims[i]);
        }
        // Prim colors right after the prim rows.
        int cBase = row;
        row += ColorRows(prims.Count);

        // Slots are assigned up front (in tree order), so rows are fixed before lazy emission.
        var warpRow = new Dictionary<int, int>();
        var warps = new List<int>();
        foreach (var n in tree.Nodes)
            if (n.Op.IsWarp() && !n.Hidden && liveWarps.Contains(n.Id))
            {
                warpRow[n.Id] = row;
                row += WarpRows(n.Op);
                warps.Add(n.Id);
            }
        // Node transforms after the warps.
        var mRow = new Dictionary<int, int>();
        foreach (var n in MatrixNodes(tree))
        {
            mRow[n.Id] = row;
            row += Placement.ShaderRows;
        }
        int kBase = row;
        var kSlot = new Dictionary<int, int>();
        var ks = new List<double>();
        foreach (var n in tree.Nodes)
            if (!n.Op.IsWarp())
            {
                kSlot[n.Id] = ks.Count;
                ks.Add(n.K);
            }

        // map: float distances. color: the same DAG over vec4(rgb, d) (same variable names), so the shaded color follows the blend.
        var fillets = new Dictionary<FrepOperand, string>();
        foreach (var (target, field) in FilletPlan.Build(tree, prims, ids))
        {
            while (ks.Count % 4 != 0) ks.Add(0);
            int start = kBase + ks.Count / 4;
            foreach (var r in field.Rows) ks.AddRange([r.X, r.Y, r.Z, r.W]);
            fillets[target] = $"{start}, {start + field.Rows.Length}";
        }
        var map = new StringBuilder();
        var color = new StringBuilder();
        var helpers = new StringBuilder();
        if (fillets.Count > 0) helpers.AppendLine(FilletShader.Source);
        var repeatFn = new HashSet<int>();
        void Both(string line) { map.Append(line); color.Append(line); }
        var memo = new Dictionary<(FrepOperand, int), string?>();
        var fns = new SortedDictionary<string, UserFnProgram>(StringComparer.Ordinal); // FFunctions reached, by hash
        int contexts = 1;
        static string Suffix(int c) => c == 0 ? "" : $"_{c}";
        static string Point(int c) => c == 0 ? "p" : $"q{c}";
        static string Row(int r) => $"sceneRow({r})";

        string? Eval(FrepOperand o, int c)
        {
            if (memo.TryGetValue((o, c), out var v)) return v;
            v = o.IsNode ? EvalNode(o.NodeId, c) : EvalPrim(o.ObjectId, c);
            return memo[(o, c)] = v;
        }

        string? EvalPrim(Guid id, int c)
        {
            if (!index.TryGetValue(id, out var i)) return null;
            if (prims[i].Kind == SdKind.User)
            {
                if (prims[i].Fn?.Program is not { } program) return null; // doesn't compile: missing leaf
                fns[program.Hash] = program;
            }
            var v = $"p{i}{Suffix(c)}";
            var term = Term(prims[i], primRow[i], Point(c), fillet: fillets.GetValueOrDefault(FrepOperand.Object(id)));
            map.Append($"    float {v} = {term};\n");
            color.Append($"    vec4 {v} = vec4(unpackColor(sceneRow({cBase + i / 4}).{"xyzw"[i % 4]}), {term});\n");
            return v;
        }

        string? EvalNode(int id, int c)
        {
            if (tree.Find(id) is not { Hidden: false } n) return null;
            if (!mRow.TryGetValue(id, out var mr)) return EvalBody(n, c, $"n{id}{Suffix(c)}");
            // Node transform M: the body in a context of its own at M⁻¹ p, its value scaled by s(M). Color = body's.
            int cm = contexts++;
            Both($"    vec3 {Point(cm)} = place({Point(c)}, {Row(mr)}, {Row(mr + 1)}, {Row(mr + 2)});\n");
            if (EvalBody(n, cm, $"b{id}{Suffix(cm)}") is not { } body) return null;
            var vm = $"n{id}{Suffix(c)}";
            map.Append($"    float {vm} = {body} * {Row(mr + 3)}.x;\n");
            color.Append($"    vec4 {vm} = vec4({body}.rgb, {body}.w * {Row(mr + 3)}.x);\n");
            return vm;
        }

        string? EvalBody(FrepNode n, int c, string v)
        {
            int id = n.Id;
            if (n.Op.IsWarp())
            {
                if (n.Operands.Length == 0) return null;
                if (!warpRow.TryGetValue(id, out var r)) return Eval(n.Operands[0], c); // line/box deleted: unwarped
                int cc = contexts++;
                string p = Point(c), q = Point(cc), l = $"l{cc}";
                if (n.Op == FrepOp.Repeat)
                {
                    // Min over every copy that can be nearest (repeatCells); child re-emitted once, inside the cell loop.
                    string a = $"a{cc}", b = $"b{cc}", rows = $"{Row(r)}, {Row(r + 1)}, {Row(r + 2)}";
                    map.Append($"    float {v} = 1e20;\n");
                    color.Append($"    vec4 {v} = vec4(0.0, 0.0, 0.0, 1e20);\n");
                    Both($"    ivec3 {a}, {b}; repeatCells({p}, {rows}, {Row(r + 3)}, {Row(r + 4)}, {Row(r + 5)}, {a}, {b});\n" +
                         $"    for (int k{cc} = {a}.z; k{cc} <= {b}.z; k{cc}++)\n" +
                         $"    for (int j{cc} = {a}.y; j{cc} <= {b}.y; j{cc}++)\n" +
                         $"    for (int i{cc} = {a}.x; i{cc} <= {b}.x; i{cc}++)\n" +
                         $"    {{\n    vec3 {q} = repeatAt({p}, {rows}, ivec3(i{cc}, j{cc}, k{cc}));\n");
                    var copy = Eval(n.Operands[0], cc);
                    if (copy != null)
                    {
                        map.Append($"    {v} = min({v}, {copy});\n");
                        color.Append($"    {v} = cmin({v}, {copy}, 0.0);\n");
                    }
                    Both("    }\n");
                    return copy == null ? null : v;
                }
                Both(n.Op == FrepOp.Twist
                    ? $"    float {l}; vec3 {q} = opTwist({p}, {Row(r)}, {Row(r + 1)}, {l});\n"
                    : $"    float {l}; vec3 {q} = opBend({p}, {Row(r)}, {Row(r + 1)}, {Row(r + 2)}, {l});\n");
                if (Eval(n.Operands[0], cc) is not { } child) return null;
                // Twist/bend stretch space; dividing by the local Lipschitz bound keeps steps conservative. Color = child's.
                map.Append($"    float {v} = {child} / {l};\n");
                color.Append($"    vec4 {v} = vec4({child}.rgb, {child}.w / {l});\n");
                return v;
            }

            // Blend sits above a Repeat and fillets its copies. The Repeat node itself stays a hard warp.
            if (n.Op == FrepOp.Blend)
            {
                if (n.Operands.Length == 0) return null;
                var only = n.Operands[0];
                if (only.IsNode && tree.Find(only.NodeId) is { Op: FrepOp.Repeat, Hidden: false } rep
                    && warpRow.TryGetValue(rep.Id, out var rr) && rep.Operands.Length > 0)
                {
                    if (!EmitRepeat(n, rep, rr, c, v)) return null;
                    return v;
                }
                return Eval(only, c);
            }

            // Offset moves the child's surface: positive k grows the solid (d - k).
            if (n.Op == FrepOp.Offset)
            {
                if (n.Operands.Length == 0 || Eval(n.Operands[0], c) is not { } shifted) return null;
                int off = kSlot[id];
                var ok = $"sceneRow({kBase + off / 4}).{"xyzw"[off % 4]}";
                map.Append($"    float {v} = {shifted} - {ok};\n");
                color.Append($"    vec4 {v} = vec4({shifted}.rgb, {shifted}.w - {ok});\n");
                return v;
            }

            var terms = n.Operands.Select(o => Eval(o, c)).ToList();
            int slot = kSlot[id];
            var k = $"sceneRow({kBase + slot / 4}).{"xyzw"[slot % 4]}";
            bool started = false, added = false;
            for (int i = 0; i < terms.Count; i++)
            {
                if (terms[i] is not { } t) continue;
                var mode = n.ModeAt(i);
                if (!started)
                {
                    if (mode != FrepMode.Add) continue;
                    map.Append($"    float {v} = {t};\n");
                    color.Append($"    vec4 {v} = {t};\n");
                    started = true;
                    continue;
                }
                added |= mode == FrepMode.Add;
                if (n.Operands[i].IsNode && fillets.TryGetValue(n.Operands[i], out var join))
                {
                    string Join(string suffix)
                    {
                        string minus = mode == FrepMode.Add ? "-" : "";
                        string other = mode == FrepMode.Intersect ? "" : "-";
                        return $"{minus}filletJoin({Point(c)}, {minus}{v}{suffix}, {other}{t}{suffix}, {join})";
                    }
                    map.Append($"    {v} = {Join("")};\n");
                    if (mode != FrepMode.Subtract)
                        color.Append($"    if ({t}.w {(mode == FrepMode.Add ? "<" : ">")} {v}.w) {v}.rgb = {t}.rgb;\n");
                    color.Append($"    {v}.w = {Join(".w")};\n");
                    continue;
                }
                map.Append(mode switch
                {
                    FrepMode.Add => $"    {v} = smin({v}, {t}, {k});\n",
                    FrepMode.Intersect => $"    {v} = smax({v}, {t}, {k});\n",
                    _ => $"    {v} = smax({v}, -{t}, {k});\n",
                });
                color.Append(mode switch
                {
                    FrepMode.Add => $"    {v} = cmin({v}, {t}, {k});\n",
                    FrepMode.Intersect => $"    {v} = cmax({v}, {t}, {k});\n",
                    _ => $"    {v} = csub({v}, {t}, {k});\n",
                });
            }
            if (!started) return null;
            // FZebra: the hit point lies on this union's surface (incl. its blend fillets).
            if (added) color.Append($"    zeb = max(zeb, 1.0 - step(tol, abs({v}.w)));\n");
            return v;
        }

        // One function for the repeated child, then a fold of smin over the nearest cell and its neighbors.
        // The blend node's k drives it. k = 0 visits only the nearest cell (a hard repeat). k > 0 also visits
        // the 26 adjacent cells, so every copy fillets into its neighbors.
        bool EmitRepeat(FrepNode blend, FrepNode rep, int r, int c, string v)
        {
            if (!repeatFn.Contains(rep.Id))
            {
                int fc = contexts++;
                var savedMap = map;
                var savedColor = color;
                map = new StringBuilder();
                color = new StringBuilder();
                var child = Eval(rep.Operands[0], fc);
                var bodyMap = map;
                var bodyColor = color;
                map = savedMap;
                color = savedColor;
                if (child == null) return false;
                string arg = Point(fc);
                helpers.Append($"        float repD{rep.Id}(vec3 {arg})\n        {{\n{bodyMap}            return {child};\n        }}\n");
                helpers.Append($"        vec4 repC{rep.Id}(vec3 {arg}, float tol, inout float zeb)\n        {{\n{bodyColor}            return {child};\n        }}\n");
                repeatFn.Add(rep.Id);
            }
            int slot = kSlot[blend.Id];
            string k = $"sceneRow({kBase + slot / 4}).{"xyzw"[slot % 4]}";
            string rows = $"{Row(r)}, {Row(r + 1)}, {Row(r + 2)}, {Row(r + 3)}, {Row(r + 4)}";
            string p = Point(c);
            map.Append($$"""
                    float {{v}} = 1e20;
                    {
                        float rk = {{k}};
                        int rad = rk > 0.0 ? 1 : 0;
                        for (int dz = -1; dz <= 1; ++dz)
                        for (int dy = -1; dy <= 1; ++dy)
                        for (int dx = -1; dx <= 1; ++dx)
                        {
                            if (abs(dx) > rad || abs(dy) > rad || abs(dz) > rad) continue;
                            vec3 rq;
                            if (!repeatCell({{p}}, {{rows}}, vec3(float(dx), float(dy), float(dz)), rq)) continue;
                            {{v}} = smin({{v}}, repD{{rep.Id}}(rq), rk);
                        }
                    }

                """);
            color.Append($$"""
                    vec4 {{v}} = vec4(0.0, 0.0, 0.0, 1e20);
                    {
                        float rk = {{k}};
                        int rad = rk > 0.0 ? 1 : 0;
                        bool got = false;
                        for (int dz = -1; dz <= 1; ++dz)
                        for (int dy = -1; dy <= 1; ++dy)
                        for (int dx = -1; dx <= 1; ++dx)
                        {
                            if (abs(dx) > rad || abs(dy) > rad || abs(dz) > rad) continue;
                            vec3 rq;
                            if (!repeatCell({{p}}, {{rows}}, vec3(float(dx), float(dy), float(dz)), rq)) continue;
                            vec4 cell = repC{{rep.Id}}(rq, tol, zeb);
                            if (!got) { {{v}} = cell; got = true; }
                            else {{v}} = cmin({{v}}, cell, rk);
                        }
                        zeb = max(zeb, 1.0 - step(tol, abs({{v}}.w)));
                    }

                """);
            return true;
        }

        var referenced = tree.Nodes.SelectMany(n => n.Operands).ToHashSet();
        var roots = new List<(string Name, int Flag)>();
        var rootOps = new List<FrepOperand>();
        int selBase = kBase + KRows(ks.Count);
        map.Append("    s = 1e20;\n");
        for (int i = 0; i < prims.Count;)
        {
            if (referenced.Contains(FrepOperand.Object(ids[i]))) { i++; continue; }
            int end = i + 1;
            var prim = prims[i];
            if (prim.Kind != SdKind.User)
                while (end < prims.Count && prims[end].Kind == prim.Kind && !referenced.Contains(FrepOperand.Object(ids[end]))) end++;
            int count = end - i;
            if (count < 6)
            {
                for (; i < end; i++)
                    if (Eval(FrepOperand.Object(ids[i]), 0) is { } v)
                    {
                        roots.Add((v, rootOps.Count));
                        rootOps.Add(FrepOperand.Object(ids[i]));
                    }
                continue;
            }
            string name = $"batch{i}";
            roots.Add((name, -1));
            map.Append($"    float {name} = 1e30;\n");
            color.Append($"    vec4 {name} = vec4(1e30);\n");
            Both($"    [[dont_unroll]] for (int j = 0; j < {count}; j++)\n    {{\n" +
                 $"        int baseRow = {primRow[i]} + {Rows(prim)} * j;\n");
            map.Append($"        int flag = {rootOps.Count} + j;\n" +
                       $"        int bits = int(sceneRow({selBase} + flag / 96)[(flag / 24) % 4]);\n" +
                       $"        bool chosen = (bits & (1 << (flag % 24))) != 0;\n");
            if (prim.Kind == SdKind.Extrude)
            {
                Both("""
                            vec3 localPoint = toLocalAffine(p, sceneRow(baseRow), sceneRow(baseRow + 1), sceneRow(baseRow + 2), sceneRow(baseRow + 3));
                            vec4 grid = sceneRow(baseRow + 4);
                            vec2 offset = localPoint.xy - grid.xy;
                            vec2 gap = max(-offset, offset - grid.z * sceneRow(baseRow + 5).xy);
                            float lower = max(gap.x, gap.y) * sceneRow(baseRow + 3).w;

                    """);
                map.Append($"        if (lower > {name} && (!chosen || lower > s)) continue;\n");
                color.Append($"        if (lower > {name}.w) continue;\n");
            }
            Both($"        float value = {Term(prim, 0, "p", true)};\n");
            map.Append($"        {name} = min({name}, value);\n" +
                       $"        if (chosen) s = min(s, value);\n");
            color.Append($"        int pi = {i} + j;\n" +
                         $"        vec3 rgb = unpackColor(sceneRow({cBase} + pi / 4)[pi % 4]);\n" +
                         $"        {name} = cmin({name}, vec4(rgb, value), 0.0);\n");
            Both("    }\n");
            for (; i < end; i++) rootOps.Add(FrepOperand.Object(ids[i]));
        }
        foreach (var n in tree.Nodes)
            if (!referenced.Contains(FrepOperand.Node(n.Id)) && Eval(FrepOperand.Node(n.Id), 0) is { } v)
            {
                roots.Add((v, rootOps.Count));
                rootOps.Add(FrepOperand.Node(n.Id));
            }
        if (roots.Count == 0) return (null, ks, warps, rootOps);

        foreach (var (name, i) in roots)
        {
            if (i < 0) continue;
            double scale = 1.0 / (1 << (i % 24)); // exact power of two
            map.Append($"    if (mod(floor(sceneRow({selBase + i / 96}).{"xyzw"[i / 24 % 4]} * {scale.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}), 2.0) > 0.5) s = min(s, {name});\n");
        }

        map.Append($"    float d = {roots[0].Name};\n");
        color.Append($"    vec4 c = {roots[0].Name};\n");
        foreach (var (r, _) in roots.Skip(1))
        {
            map.Append($"    d = min(d, {r});\n");
            color.Append($"    c = cmin(c, {r}, 0.0);\n");
        }

        int dataRows = selBase + SelRows(rootOps.Count);
        bool textured = prims.Any(p => p.TextureKey != null);
        bool brep = prims.Any(p => p.Solid != null);
        var key = dataRows + "\n" + textured + brep + "\n" + string.Join(",", fns.Keys) + "\n" + helpers + "\n" + map + "\n" + color;
        if (!cache.TryGetValue(key, out var src))
        {
            var userFns = string.Concat(fns.Values.Select(f => f.Glsl(UserFnName(f)).TrimEnd() + "\n"));
            cache[key] = src = new ShaderSource(Vertex, Fragment(dataRows, userFns, helpers.ToString(), map.ToString(), color.ToString(), textured, brep, fillets.Count > 0))
            {
                Layout = Layout(prims, warps.Select(id => tree.Find(id)!.Op), ks.Count, mRow.Count, rootOps.Count)
                    + (fillets.Count == 0 ? "" : "|F" + string.Join(";", fillets.Values)),
                Background = true,
                SceneData = textured,
                RowTexture = dataRows > MaxDataRows,
            };
        }
        return (src, ks, warps, rootOps);
    }

    /// The shared GLSL library (also callable from user code).
    static string Library => UserFnLibrary.Glsl;

    static string GBuffer => OperatingSystem.IsWindows()
        ? "layout(location = 1) out vec4 outPos;\nlayout(location = 2) out vec4 outNrm;\n#define GB(pos, nrm) outPos = pos; outNrm = nrm;"
        : "#define GB(pos, nrm)";

    static string Fragment(int dataRows, string userFns, string helpers, string map, string color, bool textured, bool brep, bool filleted) => $$"""
        #version 450
        #extension GL_EXT_control_flow_attributes : require
        {{(textured ? TextureDecl : "")}}
        layout(location = 0) in vec2 vNdc;
        layout(location = 0) out vec4 outColor;
        {{GBuffer}}
        layout(std140, set = 0, binding = 0) uniform Frame
        {
            vec4 camPos;     // xyz eye; w = 1 perspective, 0 parallel
            vec4 camX;       // xyz unit right
            vec4 camY;       // xyz unit up
            vec4 camZ;       // xyz unit view direction; w = near
            vec4 frustum;    // left, right, bottom, top (camera coords, at near)
            vec4 params;     // x = silhouette inset (screen px), y = eps per unit t, z = eps const, w unused
            vec4 bound;      // xyz center, w radius: sphere enclosing the (warped) scene + smooth-union growth; w <= 0 = empty
            vec4 zebraCfg;   // FZebra on unions: x = stripe count (0 = off), y = 1 vertical / 0 horizontal, z/w = colors (0xRRGGBB)
            vec4 selColor;   // rgb selection color, w = selection band width (screen px)
            {{(dataRows <= MaxDataRows ? $"vec4 data[{dataRows}];" : "")}}
        } u;
        {{(dataRows <= MaxDataRows ? "#define sceneRow(i) u.data[i]" : RowTextureDecl)}}

        const vec3 GREY = vec3(0.78);

        {{Library}}
        vec3 unpackColor(float packed)
        {
            // round, not +0.5: above 2^23 floats step by 1, so 0xFFFFFF + 0.5 rounds up to 0x1000000 (white came out black).
            uint c = uint(round(packed));
            return vec3(float((c >> 16) & 255u), float((c >> 8) & 255u), float(c & 255u)) / 255.0;
        }
        // Same ops over vec4(rgb, d). Colors mix with IQ's smin weight, so they fade across the blend region
        // (|a - b| < k) and are pure away from it; k = 0 picks the nearer operand's color.
        vec4 cmin(vec4 a, vec4 b, float k)
        {
            if (k <= 0.0) return a.w < b.w ? a : b;
            float h = clamp(0.5 + 0.5 * (b.w - a.w) / k, 0.0, 1.0);
            return vec4(mix(b.rgb, a.rgb, h), smin(a.w, b.w, k));
        }
        vec4 cmax(vec4 a, vec4 b, float k)
        {
            if (k <= 0.0) return a.w > b.w ? a : b;
            float h = clamp(0.5 + 0.5 * (a.w - b.w) / k, 0.0, 1.0);
            return vec4(mix(b.rgb, a.rgb, h), smax(a.w, b.w, k));
        }
        vec4 csub(vec4 a, vec4 b, float k) { return vec4(a.rgb, smax(a.w, -b.w, k)); } // cut faces keep the base's color
        // Affine map by three rows (xyz linear row, w translation): a node transform's inverse M⁻¹.
        vec3 place(vec3 p, vec4 a, vec4 b, vec4 c) { return vec3(dot(a.xyz, p) + a.w, dot(b.xyz, p) + b.w, dot(c.xyz, p) + c.w); }
        vec3 toLocal(vec3 p, vec4 o, vec4 x, vec4 y)
        {
            vec3 d = p - o.xyz;
            return vec3(dot(d, x.xyz), dot(d, y.xyz), dot(d, cross(x.xyz, y.xyz)));
        }
        // x, y, z are the rows of A⁻¹. For a rigid frame they are the frame axes, so this matches toLocal.
        vec3 toLocalAffine(vec3 p, vec4 o, vec4 x, vec4 y, vec4 z)
        {
            vec3 d = p - o.xyz;
            return vec3(dot(d, x.xyz), dot(d, y.xyz), dot(d, z.xyz));
        }

        // IQ, https://iquilezles.org/articles/distfunctions/ (all in local space, Y-up)
        float sdSphere(vec3 p, vec4 s) { return length(p - s.xyz) - s.w; }

        // Domain warps: return the point to evaluate the child at; lip = local Lipschitz bound (child distance gets divided by it).
        // Twist: a = (line start, rate rad/unit), d = (unit dir, extent = child radius around the axis, clamps the bound).
        vec3 opTwist(vec3 p, vec4 a, vec4 d, out float lip)
        {
            vec3 v = p - a.xyz;
            float h = dot(v, d.xyz);
            vec3 r = v - d.xyz * h;
            float ang = -a.w * h, c = cos(ang), s = sin(ang);
            float sh = abs(a.w) * min(length(r), d.w);
            lip = 0.5 * (sh + sqrt(sh * sh + 4.0)); // largest singular value of a shear by sh
            return a.xyz + d.xyz * h + r * c + cross(d.xyz, r) * s;
        }
        // Bend: a = (line start, length L), d = (unit dir, total angle >= 0), n = (unit bend direction, min radius for the bound).
        // [0, L] along d bends into an arc toward n; straight (rigid) before the start and past the end.
        vec3 opBend(vec3 p, vec4 a, vec4 d, vec4 n, out float lip)
        {
            lip = 1.0;
            float beta = d.w, L = a.w;
            vec3 v = p - a.xyz;
            float h = dot(v, d.xyz);
            if (beta < 1e-5 || h <= 0.0) return p;
            float y = dot(v, n.xyz);
            vec3 b = v - d.xyz * h - n.xyz * y;
            float R = L / beta;
            vec2 c = vec2(h, R - y); // from the arc center
            float alpha = atan(c.x, c.y), h0, y0;
            if (alpha <= beta)
            {
                float rho = length(c);
                h0 = R * alpha;
                y0 = R - rho;
                lip = max(1.0, R / max(rho, n.w));
            }
            else
            {
                vec2 q = vec2(h, y) - R * vec2(sin(beta), 1.0 - cos(beta)); // from the arc end
                h0 = L + dot(q, vec2(cos(beta), sin(beta)));
                y0 = dot(q, vec2(-sin(beta), cos(beta)));
            }
            return a.xyz + d.xyz * h0 + n.xyz * y0 + b;
        }
        // Limited repetition (iquilezles.org/articles/sdfrepetition): o = (anchor = child center, spacing x), x = (unit box X,
        // spacing y), y = (unit box Y, spacing z), lo/hi = copy index range per axis (box axes), r = child half-extent in cells.
        // [c0, c1] = cells whose copy can be nearest to p: nearest cell + its neighbor on p's side (2x2x2), wider if copies
        // overlap (r > 0.5). Past that range a copy is always farther than its neighbor one cell closer to p.
        void repeatCells(vec3 p, vec4 o, vec4 x, vec4 y, vec4 lo, vec4 hi, vec4 r, out ivec3 c0, out ivec3 c1)
        {
            vec3 l = toLocal(p, o, x, y) / max(vec3(o.w, x.w, y.w), vec3(1e-9));
            vec3 a = clamp(round(l), lo.xyz, hi.xyz);
            vec3 fwd = ceil(r.xyz), back = max(ceil(r.xyz - 0.5), 0.0);
            bvec3 up = greaterThanEqual(l, a);
            c0 = ivec3(max(a - mix(fwd, back, up), lo.xyz));
            c1 = ivec3(min(a + mix(back, fwd, up), hi.xyz));
        }
        vec3 repeatAt(vec3 p, vec4 o, vec4 x, vec4 y, ivec3 c)
        {
            vec3 i = vec3(c) * vec3(o.w, x.w, y.w);
            return p - x.xyz * i.x - y.xyz * i.y - cross(x.xyz, y.xyz) * i.z;
        }
        // Neighbor copy for the blend above a Repeat. An offset that would fall outside the box is rejected
        // instead of clamped: clamping lands on a copy already in the fold, and smin of a field with itself
        // grows it by k/4 (the outer copies, several times over at a corner).
        bool repeatCell(vec3 p, vec4 o, vec4 x, vec4 y, vec4 lo, vec4 hi, vec3 delta, out vec3 q)
        {
            vec3 s = vec3(o.w, x.w, y.w);
            vec3 id = clamp(round(toLocal(p, o, x, y) / max(s, vec3(1e-9))), lo.xyz, hi.xyz) + delta;
            q = p - x.xyz * id.x * s.x - y.xyz * id.y * s.y - cross(x.xyz, y.xyz) * id.z * s.z;
            return all(greaterThanEqual(id, lo.xyz)) && all(lessThanEqual(id, hi.xyz));
        }
        {{(textured ? TextureLib : "")}}
        // FFunctions (user code, see UserFn/), one per distinct program.
        {{userFns}}
        {{helpers}}
        // s = distance to the selected roots (1e20 if none). map() drops it, so its code is dead there.
        float mapSel(vec3 p, out float s)
        {
        {{map}}    return d;
        }
        float map(vec3 p) { float s; return mapSel(p, s); }
        float selDist(vec3 p) { float s; mapSel(p, s); return s; }
        // Only evaluated once per hit pixel, so the hot march loop stays float-only.
        // zeb = 1 if p is within tol of a union node's surface (FZebra), else 0.
        vec3 sceneColor(vec3 p, float tol, out float zeb)
        {
            zeb = 0.0;
        {{color}}    return c.rgb;
        }
        // FZebra (Rhino-style): bands of the reflected view direction, measured in the camera frame so the stripes
        // follow the view. Vertical stripes vary with the reflection's left/right component, horizontal with up/down.
        vec3 zebra(vec3 rd, vec3 n)
        {
            vec3 r = reflect(rd, n);
            float s = u.zebraCfg.y > 0.5 ? dot(r, u.camX.xyz) : dot(r, u.camY.xyz);
            float a = acos(clamp(s, -1.0, 1.0)) / 3.14159265 * u.zebraCfg.x;
            return step(0.5, fract(a)) > 0.5 ? unpackColor(u.zebraCfg.w) : unpackColor(u.zebraCfg.z);
        }

        void main()
        {
            vec2 f = vNdc * 0.5 + 0.5;
            vec2 xy = mix(u.frustum.xz, u.frustum.yw, f);
            bool persp = u.camPos.w > 0.5;
            float near = u.camZ.w;
            vec3 ro, rd;
            if (persp)
            {
                ro = u.camPos.xyz;
                rd = normalize(u.camX.xyz * xy.x + u.camY.xyz * xy.y + u.camZ.xyz * near);
            }
            else
            {
                ro = u.camPos.xyz + u.camX.xyz * xy.x + u.camY.xyz * xy.y;
                rd = u.camZ.xyz;
            }
            // March only through the scene's bounding sphere, not Rhino's near/far: Rhino moves its clip planes
            // around while zooming, and starting a ray past the front of a surface lands inside the SDF (instant
            // hit, interior-gradient normals, i.e. the shape looks sliced).
            vec3 oc = ro - u.bound.xyz;
            float bb = dot(oc, rd);
            vec3 perp = oc - bb * rd; // closest approach; avoids |oc|^2 - r^2 cancellation when zoomed far out
            float disc = u.bound.w * u.bound.w - dot(perp, perp);
            if (u.bound.w <= 0.0 || disc < 0.0) discard;
            float h = sqrt(disc);
            float t = -bb - h, tMax = -bb + h;
            if (persp) t = max(t, 0.0); // nothing behind the eye
            if (tMax < t) discard;
            float eps = 0.0;
            bool hit = false;
            // Closest approach to a selected root in front of the hit: field value / pixel at the step where it was smallest.
            float nearSel = 1e20, tNear = 0.0, s = 1e20;
            for (int i = 0; i < 256; i++)
            {
                eps = u.params.z + u.params.y * t; // half-pixel footprint at t
                // Shrink the surface by params.x pixels so Rhino's wires stay visible around the shading.
                float d = mapSel(ro + rd * t, s) + u.params.x * 2.0 * eps;
                if (d < eps) { hit = true; break; }
                float ratio = s / (2.0 * eps);
                if (ratio < nearSel) { nearSel = ratio; tNear = t; }
                t += d{{(filleted ? " * 0.7" : brep ? " * 0.8" : "")}};
                if (t > tMax) break;
            }
            // Selection band: just outside a selected root's silhouette, in front of whatever the ray hits (not on the root).
            // Fields that underestimate distance (ellipsoids, placements, node transforms) would widen it, so the width
            // is measured as value / |gradient| (first-order distance to the surface) at the closest approach.
            bool onSelected = hit && s < 2.0 * eps; // the hit surface is a selected root's (it is the field's min there)
            bool needSel = !onSelected && nearSel < 4.0 * u.selColor.w;
            if (!needSel && !hit) discard;
            float en = u.params.z + u.params.y * tNear;
            vec3 pn = ro + rd * tNear;
            vec3 p = ro + rd * t;
            vec3 g = vec3(0.0), n = vec3(0.0);
            [[dont_unroll]] for (int j = needSel ? 0 : 4; j < (hit ? 8 : 4); j++)
            {
                int m = j & 3;
                vec3 o = vec3(((m + 3) >> 1) & 1, (m >> 1) & 1, m & 1) * 2.0 - 1.0;
                bool sel = j < 4;
                float sv;
                float dv = mapSel(sel ? pn + o * en : p + o * eps, sv);
                if (sel) g += o * sv; else n += o * dv;
            }
            if (needSel)
            {
                g /= 4.0 * en;
                float dist = nearSel * 2.0 * en / max(length(g), 1e-6);
                if (dist / (2.0 * en) < u.selColor.w) { outColor = vec4(u.selColor.rgb, 1.0); GB(vec4(0.0, 0.0, 0.0, -2.0), vec4(0.0)); return; }
            }
            if (!hit) discard;
            n = normalize(n);
            // Object display color, lit as before: world +Z up = full color, -Z down = GREY x color.
            // The hit sits up to ~(1 + 2 x inset) eps inside the true surface; tol covers that with margin.
            float zeb;
            vec3 col = sceneColor(p, eps * (4.0 + 2.0 * u.params.x), zeb);
            // Zebra stripes are unlit (like Rhino's), so their edges read cleanly.
            if (u.zebraCfg.x > 0.0 && zeb > 0.5) { outColor = vec4(zebra(rd, n), 1.0); GB(vec4(p, -1.0), vec4(n, 0.0)); return; }
            outColor = vec4(col * mix(GREY, vec3(1.0), n.z * 0.5 + 0.5), 1.0);
            GB(vec4(p, 1.0), vec4(n, 0.0));
        }
        """;

    const string RowTextureDecl = """
        layout(set = 0, binding = 2) uniform sampler2D sceneRows;
        vec4 sceneRow(int i) { return texelFetch(sceneRows, ivec2(i & 1023, i >> 10), 0); }
        """;

    const string TextureDecl = "layout(set = 0, binding = 1) uniform sampler2D sceneData;";

    static readonly string TextureLib = $$"""
        vec4 sceneTexel(int i) { return texelFetch(sceneData, ivec2(i & 1023, i >> 10), 0); }
        float sdBrep(vec3 p, vec4 grid, float cell)
        {
            vec3 local = p / cell + grid.xyz * 0.5;
            vec3 q = clamp(local, vec3(0.0), grid.xyz);
            ivec3 i = ivec3(min(floor(q), grid.xyz - 1.0));
            vec3 f = q - vec3(i);
            int baseIndex = int(grid.w);
            vec4 v = sceneTexel(baseIndex + i.x + int(grid.x) * (i.y + int(grid.y) * i.z));
            float width = cell;
            [[dont_unroll]] for (int j = 0; j < {{SolidGrid.MaxDepth}} && v.x < 0.0; ++j)
            {
                f *= 2.0;
                ivec3 bit = ivec3(min(f, vec3(1.0)));
                f -= vec3(bit);
                v = sceneTexel(baseIndex + int(-v.x) - 1 + bit.x + 2 * bit.y + 4 * bit.z);
                width *= 0.5;
            }
            bool farCell = v.y < 0.0;
            if (farCell) v.y = -v.y - 1.0;
            vec4 hi = floor(v * (1.0 / 4096.0));
            vec4 lo = v - hi * 4096.0;
            vec4 xy = mix(lo, hi, f.z) - 2048.0;
            vec2 row = mix(xy.xy, xy.zw, f.y);
            float d = mix(row.x, row.y, f.x) * width * (farCell ? 1.0 / 16.0 : 1.0 / 512.0);
            vec3 outside = (local - q) * cell;
            if (dot(outside, outside) > 0.0)
            {
                vec3 g = vec3(row.y - row.x, mix(xy.z - xy.x, xy.w - xy.y, f.x),
                    mix(mix(hi.x - lo.x, hi.y - lo.y, f.x), mix(hi.z - lo.z, hi.w - lo.w, f.x), f.y));
                d = length(outside + d * g * inversesqrt(max(dot(g, g), 1e-8)));
            }
            return d;
        }
        void profileSeg(vec2 p, int t, inout float pos, inout float neg)
        {
            vec4 a = sceneTexel(t), b = sceneTexel(t + 1);
            vec2 w = p - a.xy;
            float x = dot(w, a.zw), y = a.z * w.y - a.w * w.x;
            float k = b.x, hc = b.y, ye = b.z;
            float cosH = 1.0 - k * ye;
            float ax = abs(x);
            float d2, sg;
            if (cosH * ax > hc * (1.0 - k * y))
            {
                vec2 v = vec2(ax - hc, y - ye);
                d2 = dot(v, v);
                float fe = floor(b.w / 3.0);
                float f = x > 0.0 ? fe - 1.0 : b.w - 3.0 * fe - 1.0;
                sg = f != 0.0 ? f : (cosH * v.y - k * hc * v.x > 0.0 ? -1.0 : 1.0);
            }
            else
            {
                float r2 = x * x + y * y;
                float sd = (k * r2 - 2.0 * y) / (1.0 + sqrt(max(0.0, 1.0 - 2.0 * k * y + k * k * r2)));
                d2 = sd * sd;
                sg = sd < 0.0 ? -1.0 : 1.0;
            }
            if (sg > 0.0) pos = min(pos, d2); else neg = min(neg, d2);
        }
        bool profileInside(vec2 p, int segBase, int count)
        {
            bool inside = false;
            for (int j = 0; j < count; j++)
            {
                vec4 a = sceneTexel(segBase + 2 * j), b = sceneTexel(segBase + 2 * j + 1);
                vec2 n = vec2(-a.w, a.z);
                vec2 pa = a.xy - a.zw * b.y + n * b.z, pb = a.xy + a.zw * b.y + n * b.z;
                if ((pa.y > p.y) != (pb.y > p.y) && p.x < pa.x + (p.y - pa.y) * (pb.x - pa.x) / (pb.y - pa.y)) inside = !inside;
                float k = b.x;
                if (k == 0.0) continue;
                vec2 w = p - a.xy;
                float x = dot(w, a.zw), y = a.z * w.y - a.w * w.x;
                float r2 = x * x + y * y;
                float sd = (k * r2 - 2.0 * y) / (1.0 + sqrt(max(0.0, 1.0 - 2.0 * k * y + k * k * r2)));
                if (k * sd < 0.0 && k * (b.z - y) > 0.0) inside = !inside;
            }
            return inside;
        }
        float sdProfile(vec2 p, vec4 g, vec4 n, vec4 l)
        {
            float pos = 1e30, neg = 1e30;
            int segBase = int(n.z);
            vec2 uv = (p - g.xy) / g.z;
            vec2 c = floor(uv);
            vec4 cell = vec4(0.0, g.w, 0.0, 0.0);
            bool exterior = any(lessThan(c, vec2(0.0))) || any(greaterThanEqual(c, n.xy));
            if (!exterior)
                cell = sceneTexel(int(n.w) + int(c.y) * int(n.x) + int(c.x));
            else if (l.z > 0.0)
            {
                vec2 q = uv * (2.0 / n.xy) - 1.0;
                bool horizontal = abs(q.x) >= abs(q.y);
                float major = horizontal ? q.x : q.y;
                float inv = 1.0 / abs(major);
                float u = (horizontal ? q.y : q.x) * inv * 0.5 + 0.5;
                int side = (horizontal ? 0 : 2) + (major < 0.0 ? 1 : 0);
                int band = min(int(inv * l.w), int(l.w) - 1);
                int sector = int(clamp(u * l.z, 0.0, l.z - 1.0));
                cell = sceneTexel(int(n.w) + int(n.x) * int(n.y) + (side * int(l.w) + band) * int(l.z) + sector);
            }
            int start = int(cell.x), count = int(cell.y);
            for (int j = 0; j < count; j++)
            {
                int idx = int(cell.w) + j;
                if (cell.w < 0.0)
                {
                    int e = start + j;
                    vec4 q = sceneTexel(int(l.x) + (e >> 2));
                    idx = int(q[e & 3]);
                }
                profileSeg(p, segBase + 2 * idx, pos, neg);
            }
            float best = min(pos, neg);
            float sg = pos < neg ? 1.0 : -1.0;
            if (exterior && l.z > 0.0) return sqrt(best);
            [[branch]] if (abs(pos - neg) <= 2e-5 * best + l.y) sg = profileInside(p, segBase, int(g.w)) ? -1.0 : 1.0;
            return sg * sqrt(best);
        }
        float sdExtrude(vec3 q, float h, vec4 g, vec4 n, vec4 l)
        {
            float d = sdProfile(q.xy, g, n, l);
            vec2 w = vec2(d, abs(q.z) - h);
            return min(max(w.x, w.y), 0.0) + length(max(w, 0.0));
        }
    """;

    sealed record RowCache(FrepSceneData Scene, double[] Mask, SceneTexture Texture);
    static RowCache? lastRows;
    static long rowVersion;

    static SceneTexture PackRows(FrepSceneData scene, double[] mask)
    {
        if (lastRows is { } last && ReferenceEquals(scene, last.Scene) && mask.AsSpan().SequenceEqual(last.Mask))
            return last.Texture;
        var u = new Uniforms();
        WriteRows(u, scene, mask);
        var rows = u.Values;
        const int stride = SceneTexture.Width * 4;
        int height = (rows.Length + stride - 1) / stride;
        if (height > SceneTexture.MaxHeight) throw new InvalidOperationException("Scene exceeds the GPU texture size limit");
        var data = new float[height * stride];
        rows.CopyTo(data);
        var texture = new SceneTexture(data, height, Interlocked.Increment(ref rowVersion));
        lastRows = new RowCache(scene, mask, texture);
        return texture;
    }

    public static byte[] SceneUniforms(RhinoViewport vp, FrepSceneData scene, out SceneTexture? rows, IReadOnlyCollection<FrepOperand>? selectedRoots = null)
    {
        vp.GetFrustum(out var l, out var r, out var b, out var t, out var near, out var far);
        var persp = vp.IsPerspectiveProjection;
        var px = Math.Max(1, vp.Size.Width);
        var slope = (r - l) / px * 0.5; // half-pixel footprint
        var dir = -vp.CameraZ;
        var u = new Uniforms()
            .Vec4(vp.CameraLocation.X, vp.CameraLocation.Y, vp.CameraLocation.Z, persp ? 1 : 0)
            .Vec4(vp.CameraX.X, vp.CameraX.Y, vp.CameraX.Z)
            .Vec4(vp.CameraY.X, vp.CameraY.Y, vp.CameraY.Z)
            .Vec4(dir.X, dir.Y, dir.Z, near)
            .Vec4(l, r, b, t)
            .Vec4(SilhouetteInsetPx, persp ? slope / near : 0, persp ? 0 : slope, 0);
        var (center, radius) = Bound(scene);
        u.Vec4(center.X, center.Y, center.Z, radius);
        u.Vec4(Display.FrepSettings.Zebra ? Math.Max(1, Display.FrepSettings.ZebraStripes) : 0,
            Display.FrepSettings.ZebraVertical ? 1 : 0,
            PackColor(Display.FrepSettings.ZebraColor1), PackColor(Display.FrepSettings.ZebraColor2));
        var sc = Rhino.ApplicationSettings.AppearanceSettings.SelectedObjectColor;
        u.Vec4(sc.R / 255.0, sc.G / 255.0, sc.B / 255.0, SelectionBandPx);
        var mask = new double[4 * SelRows(scene.Roots.Count)];
        if (selectedRoots is { Count: > 0 })
        {
            if (selectedRoots.Count > 8 && selectedRoots is not IReadOnlySet<FrepOperand>)
                selectedRoots = selectedRoots.ToHashSet();
            for (int i = 0; i < scene.Roots.Count; i++)
                if (selectedRoots.Contains(scene.Roots[i])) mask[i / 24] += 1 << (i % 24);
        }
        rows = scene.Program?.RowTexture == true ? PackRows(scene, mask) : null;
        if (rows == null) WriteRows(u, scene, mask);
        return u.ToBytes();
    }

    static void WriteRows(Uniforms u, FrepSceneData scene, double[] mask)
    {
        // Same order as Compile(): prim rows, colors, warp rows, node transforms, k's, then root selection flags.
        foreach (var prim in scene.Primitives)
        {
            var (kind, f, v) = prim;
            u.Vec4(f.Origin.X, f.Origin.Y, f.Origin.Z, prim.Solid?.Grid.Step ?? v.X);
            if (kind == SdKind.Sphere) continue;
            if (kind == SdKind.Ellipsoid)
            {
                u.Vec4(f.XAxis.X, f.XAxis.Y, f.XAxis.Z, v.Y)
                 .Vec4(f.YAxis.X, f.YAxis.Y, f.YAxis.Z, v.Z);
                continue;
            }
            LocalRows(prim, out var rx, out var ry, out var rz, out var lip);
            u.Vec4(rx.X, rx.Y, rx.Z, v.Y)
             .Vec4(ry.X, ry.Y, ry.Z, v.Z)
             .Vec4(rz.X, rz.Y, rz.Z, lip);
            if (prim.Solid is { } solid)
            {
                var grid = solid.Grid;
                u.Vec4(grid.X, grid.Y, grid.Z, scene.Atlas!.Bases[solid.Key]);
                continue;
            }
            if (kind == SdKind.Extrude)
            {
                ExtrudeRows(u, prim, scene.Atlas);
                continue;
            }
            if (kind != SdKind.User) continue;
            var d = UserData(prim);
            double D(int i) => i < d.Length ? d[i] : 0;
            for (int i = 0; i < d.Length; i += 4) u.Vec4(D(i), D(i + 1), D(i + 2), D(i + 3));
        }
        var cs = scene.Colors;
        double C(int i) => i < cs.Count ? PackColor(cs[i]) : 0;
        for (int i = 0; i < scene.Primitives.Count; i += 4)
            u.Vec4(C(i), C(i + 1), C(i + 2), C(i + 3));
        foreach (var w in scene.Warps) WarpUniforms(u, w);
        foreach (var n in MatrixNodes(scene.Tree))
        {
            Placement.TryRows(n.M, out var mr);
            foreach (var row in mr) u.Vec4(row.X, row.Y, row.Z, row.W);
        }
        var ks = scene.Ks;
        for (int i = 0; i < ks.Count; i += 4)
            u.Vec4(ks[i], i + 1 < ks.Count ? ks[i + 1] : 0, i + 2 < ks.Count ? ks[i + 2] : 0, i + 3 < ks.Count ? ks[i + 3] : 0);
        for (int i = 0; i < mask.Length; i += 4) u.Vec4(mask[i], mask[i + 1], mask[i + 2], mask[i + 3]);
    }

    static void ExtrudeRows(Uniforms u, SdPrimitive prim, ProfileAtlas? atlas)
    {
        if (prim.Profile is not { } profile || atlas == null || !atlas.Bases.TryGetValue(profile.Hash, out var b))
        {
            u.Vec4(0, 0, 1, 0).Vec4(0, 0, 0, 0).Vec4(0, 0, 0, 0);
            return;
        }
        var f = profile.Field;
        u.Vec4(f.GridX, f.GridY, f.Cell, f.SegmentCount)
         .Vec4(f.Nx, f.Ny, b + f.SegmentTexel, b + f.CellTexel)
         .Vec4(b + f.ListTexel, 1e-12 * f.Cell * f.Cell, f.Sectors, ProfileField.Bands);
    }

    static void WarpUniforms(Uniforms u, SdWarp w)
    {
        foreach (var r in FrepWarpMath.Rows(w)) u.Vec4(r.X, r.Y, r.Z, r.W);
    }

    /// Rows of A⁻¹ and σ_min. No stored map: the frame itself, σ_min = 1.
    internal static void LocalRows(SdPrimitive prim, out Vector3d rx, out Vector3d ry, out Vector3d rz, out double lip)
    {
        var basis = prim.Basis ?? SdfBasis.FromPlane(prim.Frame);
        if (!SdfTransforms.TryMetrics(basis, out rx, out ry, out rz, out lip, out _))
        {
            rx = prim.Frame.XAxis;
            ry = prim.Frame.YAxis;
            rz = prim.Frame.ZAxis;
            lip = 1;
        }
    }

    static double PrimRadius(SdPrimitive p)
    {
        var v = p.P;
        return p.Kind switch
        {
            SdKind.Sphere => Math.Abs(v.X),
            SdKind.Box or SdKind.Brep or SdKind.Mesh or SdKind.User => new Vector3d(v.X, v.Y, v.Z).Length, // User: the clip box
            SdKind.Torus => Math.Abs(v.X) + Math.Abs(v.Y),
            SdKind.Cylinder => Math.Sqrt(v.X * v.X + v.Y * v.Y),
            SdKind.Cone => Math.Sqrt(v.X * v.X + Math.Max(v.Y * v.Y, v.Z * v.Z)),
            SdKind.Ellipsoid => Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z))),
            SdKind.Pyramid => Math.Sqrt(v.X * v.X + 0.5 * v.Y * v.Y), // origin at base center, apex at +h
            SdKind.Extrude when p.Profile is { } pr => Math.Sqrt(Math.Pow(Math.Max(Math.Abs(pr.Field.MinX), Math.Abs(pr.Field.MaxX)), 2) + Math.Pow(Math.Max(Math.Abs(pr.Field.MinY), Math.Abs(pr.Field.MaxY)), 2) + v.X * v.X),
            _ => 0,
        };
    }

    /// Conservative world-space bounding sphere of the drawn scene, from the in-memory prims/warps (follows gumball drags).
    /// Walks the tree like Compile(): prims → spheres, nodes union their operands, live warps grow their child's box.
    static (Point3d Center, double Radius) Bound(FrepSceneData scene)
    {
        // Node transforms (a transformed blend blended again, nested ones, ...) defeat a global padding factor; the
        // CPU field's sublevel bounds propagate through the graph exactly, so use them there. Cached per snapshot.
        if (scene.Tree.Nodes.Any(n => !n.Hidden && n.HasMatrix))
        {
            var bb = sublevelBound.GetValue(scene, s =>
            {
                var f = Scene.FrepFieldBuilder.Build(s, null, out _);
                var (lo, hi) = f.Bounds();
                if (!(lo.X <= hi.X && lo.Y <= hi.Y && lo.Z <= hi.Z)) return new BoundBox(Point3d.Origin, 0);
                var b = new BoundingBox(lo.X, lo.Y, lo.Z, hi.X, hi.Y, hi.Z);
                return new BoundBox(b.Center, 0.5 * b.Diagonal.Length * 1.01 + 1e-6);
            });
            return (bb.Center, bb.Radius);
        }
        return HeuristicBound(scene);
    }

    sealed record BoundBox(Point3d Center, double Radius);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrepSceneData, BoundBox> sublevelBound = new();

    static (Point3d Center, double Radius) HeuristicBound(FrepSceneData scene)
    {
        var tree = scene.Tree;
        var prim = new Dictionary<Guid, int>();
        for (int i = 0; i < scene.Ids.Count; i++) prim[scene.Ids[i]] = i;
        var warp = new Dictionary<int, SdWarp>();
        for (int i = 0; i < scene.WarpIds.Count; i++) warp[scene.WarpIds[i]] = scene.Warps[i];
        var memo = new Dictionary<FrepOperand, BoundingBox>();

        BoundingBox Of(FrepOperand o)
        {
            if (memo.TryGetValue(o, out var b)) return b;
            b = BoundingBox.Empty;
            if (!o.IsNode)
            {
                if (prim.TryGetValue(o.ObjectId, out var i))
                {
                    var p = scene.Primitives[i];
                    double stretch = 1;
                    if (p.Basis is { } basis && SdfTransforms.TryMetrics(basis, out _, out _, out _, out _, out var sigmaMax))
                        stretch = sigmaMax;
                    var r = new Vector3d(1, 1, 1) * (PrimRadius(p) * stretch);
                    b = new BoundingBox(p.Frame.Origin - r, p.Frame.Origin + r);
                }
            }
            else if (tree.Find(o.NodeId) is { Hidden: false } n)
            {
                if (n.IsGroup)
                {
                    for (int i = 0; i < n.Operands.Length; i++)
                        if (n.ModeAt(i) != FrepMode.Subtract) b.Union(Of(n.Operands[i]));
                }
                else foreach (var c in n.Operands) b.Union(Of(c));
                if (b.IsValid && warp.TryGetValue(n.Id, out var w)) b = Warped(b, w);
                if (b.IsValid && n.HasMatrix) b.Transform(n.M); // node transform: box of the mapped corners
            }
            return memo[o] = b;
        }

        var box = BoundingBox.Empty;
        var referenced = tree.Nodes.SelectMany(n => n.Operands).ToHashSet();
        foreach (var id in scene.Ids)
            if (!referenced.Contains(FrepOperand.Object(id))) box.Union(Of(FrepOperand.Object(id)));
        foreach (var n in tree.Nodes)
            if (!referenced.Contains(FrepOperand.Node(n.Id))) box.Union(Of(FrepOperand.Node(n.Id)));
        if (!box.IsValid) return (Point3d.Origin, 0);

        // A smooth union lowers the field by up to k/4 for two operands, and by up to k for more (it
        // compounds), so pad by k per node. The ellipsoid's field underestimates distance by up to the
        // ratio of its semi-axes, so the same drop in value moves its surface that much farther.
        double pad = 0, stretch = 1;
        foreach (var n in scene.Tree.Nodes) if (!n.Op.IsWarp() && n.K > 0) pad += n.K;
        // A sheared / off-axis-scaled primitive (SDF.Linear) underestimates distance by its map's condition number, likewise.
        foreach (var p in scene.Primitives)
        {
            double s = 1;
            if (p.Kind == SdKind.Ellipsoid)
            {
                double lo = Math.Min(Math.Abs(p.P.X), Math.Min(Math.Abs(p.P.Y), Math.Abs(p.P.Z)));
                double hi = Math.Max(Math.Abs(p.P.X), Math.Max(Math.Abs(p.P.Y), Math.Abs(p.P.Z)));
                if (lo > 0) s = hi / lo;
            }
            if (p.Basis is { } basis && SdfTransforms.TryMetrics(basis, out _, out _, out _, out var lo2, out var hi2) && lo2 > 0)
                s *= hi2 / lo2;
            stretch = Math.Max(stretch, s);
        }
        double radius = 0.5 * box.Diagonal.Length + pad * stretch;
        return (box.Center, radius * 1.01 + 1e-6); // margin for float32 rounding
    }

    /// Box of a warp's output given its child's box; same as the mesher's (FrepField.WarpBox).
    internal static BoundingBox Warped(BoundingBox child, SdWarp w)
    {
        var op = w.Op switch { FrepOp.Twist => FieldOp.Twist, FrepOp.Bend => FieldOp.Bend, _ => FieldOp.Repeat };
        var (lo, hi) = FrepField.WarpBox(op, FrepWarpMath.Rows(w), (new(child.Min.X, child.Min.Y, child.Min.Z), new(child.Max.X, child.Max.Y, child.Max.Z)));
        return new BoundingBox(lo.X, lo.Y, lo.Z, hi.X, hi.Y, hi.Z);
    }
}

