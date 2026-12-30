using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Freppuccino.Csg;
using Freppuccino.Display;
using Freppuccino.Scene;
using Freppuccino.Selection;
using Freppuccino.Ui;
using Rhino;
using Rhino.Commands;
using Rhino.Display;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace Freppuccino.Commands;

[Guid("c6bd5f08-c860-4ab3-be25-7e57d1300a24")]
public sealed class FFilletCommand : Command
{
    public override string EnglishName => "FFillet";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode) => FilletSession.Run(doc, null);
}

[Guid("53064032-8aae-4174-9575-501a0978f8b8")]
public sealed class FEditFilletCommand : Command
{
    public override string EnglishName => "FEditFillet";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
        var ids = UiController.SelectedNodes(doc);
        if (ids.Count != 1 || FrepTrees.Get(doc).Find(ids[0]) is not { Op: FrepOp.Fillet } node)
        {
            RhinoApp.WriteLine("Select one fillet in the Freppuccino panel first.");
            return Result.Nothing;
        }
        return FilletSession.Run(doc, node);
    }
}

internal sealed record FilletGuide(Guid Id, SdKind Kind, int Index, int Family, Transform Frame, Point3d[] Points)
{
    public FrepOperand? Join { get; init; }
    public Point3d Mid => Points.Length == 2 ? (Points[0] + Points[1]) * 0.5 : Points[Points.Length / 2];
    public (Guid, int) Key => (Id, Index);
}

internal sealed class FilletSession(RhinoDoc doc, FrepTree original, FrepNode? edit)
{
    public static FilletSession? Active { get; private set; }
    public static FrepTree DisplayTree(RhinoDoc document, FrepTree tree) =>
        Active is { } s && s.Document == document && ReferenceEquals(s.Original, tree) ? s.Next : tree;

    public RhinoDoc Document => doc;
    FrepTree Original { get; } = original;
    FrepTree Next = original;
    readonly List<int> created = [];
    public readonly List<FilletGuide> Guides = [];
    public readonly HashSet<(Guid, int)> Chosen = [];
    public double Radius = edit?.K ?? 2;
    public bool Chain;
    public int Region = (int)(edit?.Param(1) ?? 0);
    public Point3d? Center;
    public double Size = edit?.Param(5) ?? 0;
    public double EffectiveSize => Size > 0 ? Size : Math.Max(Radius * 4, doc.ModelAbsoluteTolerance * 10);
    public double Falloff = edit?.Param(6) ?? 0;
    public FilletGuide? Anchor => Guides.FirstOrDefault(g => Chosen.Contains(g.Key));
    public FilletGuide? Last;
    readonly List<FrepOperand> joins = [];
    readonly List<FrepOperand> union = [];
    bool joinMode;
    public bool Joining => joinMode;
    public (Transform Frame, Point3d Mid)? JoinGuide;
    readonly Dictionary<FrepOperand, Transform> joinFrames = [];

    public static Result Run(RhinoDoc doc, FrepNode? edit)
    {
        if (Active != null) return Result.Nothing;
        var tree = FrepTrees.Get(doc);
        var s = new FilletSession(doc, tree, edit);
        s.Collect();
        if (s.Guides.Count == 0 && s.joins.Count == 0)
        {
            RhinoApp.WriteLine("No eligible sharp edges. Select a visible shape or a Boolean group.");
            return Result.Nothing;
        }
        if (doc.Views.ActiveView?.ActiveViewport is not { } vp) return Result.Nothing;
        var previous = vp.DisplayMode;
        bool switchMode = !FrepPicker.IsFrepView(vp);
        if (switchMode)
        {
            var mode = DisplayModeDescription.GetDisplayMode(FreppuccinoDisplayMode.Id);
            if (mode == null) return Result.Failure;
            vp.DisplayMode = mode;
        }
        var mouse = new FilletPicker(s);
        Active = s;
        try
        {
            mouse.Start();
            if (s.Guides.Count == 0) s.joinMode = true;
            s.Update();
            var result = s.Prompt();
            if (result != Result.Success) return result;
            if (!ReferenceEquals(tree, FrepTrees.Get(doc)))
            {
                RhinoApp.WriteLine("The model tree changed during selection. Run FFillet again.");
                return Result.Cancel;
            }
            Active = null;
            FrepTrees.Set(doc, s.Next, edit == null ? "Fillet" : "Edit fillet");
            UiController.SelectNode(doc, s.created[0]);
            return Result.Success;
        }
        finally
        {
            if (Active != null && switchMode && previous != null && FrepPicker.IsFrepView(vp)) vp.DisplayMode = previous;
            Active = null;
            mouse.Stop();
            FrepScene.MarkDirty();
            doc.Views.Redraw();
        }
    }

    void Collect()
    {
        var scene = FrepScene.Get(doc);
        var selected = UiController.SelectedIds(doc).ToHashSet();
        var cutters = FrepDisplaySettings.Cutters == ShapeDisplay.Hidden ? ControlOutlines.CutterObjects(doc) : [];
        var instances = FrepInstances.Compute(scene.Tree, scene.Ids).Instances;
        if (edit != null && edit.Param(FilletPlan.Header) == FilletPlan.Join)
        {
            var inst = instances.FirstOrDefault(i => i.Path.Contains(edit.Id) && !cutters.Contains(i.Object));
            if (inst == null || edit.Operands.Length != 1) return;
            var frame = Transform.Identity;
            foreach (var ancestor in inst.Path.TakeWhile(i => i != edit.Id)) frame *= Original.Find(ancestor)!.M;
            Center = frame * new Point3d(edit.Param(2), edit.Param(3), edit.Param(4));
            var target = edit.Operands[0];
            joinFrames[target] = frame;
            joins.Add(target);
            return;
        }
        var roots = FrepSelection.Roots(doc);
        if (edit == null && roots.Count >= 2 && roots.Count == selected.Count)
            union.AddRange(roots);
        var byId = scene.Ids.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => scene.Primitives[x.i]);
        foreach (var inst in instances)
        {
            if (cutters.Contains(inst.Object) || doc.Objects.FindId(inst.Object) is not { IsLocked: false, IsHidden: false, Visible: true }) continue;
            if (edit != null && !inst.Path.Contains(edit.Id)) continue;
            if (selected.Count > 0 && !selected.Contains(inst.Object.ToString("D")) && !inst.Path.Any(i => selected.Contains(FrepTree.NodeName(i)))) continue;
            var prim = byId[inst.Object];
            var frame = inst.T * FilletEdge.LocalFrame(prim);
            var edges = FilletEdge.For(prim);
            for (int i = 0; i < edges.Length; i++)
            {
                var edge = edges[i];
                if (edge.Points.Length < 2) continue;
                Guides.Add(new(inst.Object, prim.Kind, i, edge.Family, frame, edge.Points.Select(p => frame * p).ToArray()));
            }
            if (edit != null)
            {
                Center = frame * new Point3d(edit.Param(2), edit.Param(3), edit.Param(4));
                foreach (var i in FilletPlan.Edges(edit)) Chosen.Add((inst.Object, i));
                continue;
            }
            if (union.Count > 0 || selected.Count == 0) continue;
            for (int j = inst.Path.Length - 1; j >= 0; j--)
            {
                if (Original.Find(inst.Path[j]) is not { IsGroup: true } group) continue;
                var child = j + 1 == inst.Path.Length ? FrepOperand.Object(inst.Object) : FrepOperand.Node(inst.Path[j+1]);
                if (group.Operands.IndexOf(child) > 0 && !joins.Contains(child)
                    && !(child.IsNode && Original.Find(child.NodeId) is { Op: FrepOp.Fillet } f && f.Param(FilletPlan.Header) == FilletPlan.Join))
                {
                    joins.Add(child);
                    var transform = Transform.Identity;
                    for (int k = 0; k <= j; k++) transform *= Original.Find(inst.Path[k])!.M;
                    joinFrames[child] = transform;
                }
                break;
            }
        }
        if (edit == null && union.Count == 0) CollectSeams(instances, byId, cutters);
        if (union.Count > 0) joins.AddRange(union.Skip(1));
    }

    void CollectSeams(List<FrepInstance> instances, Dictionary<Guid, SdPrimitive> prims, HashSet<Guid> cutters)
    {
        bool Eligible(FrepOperand o) => !o.IsNode && !cutters.Contains(o.ObjectId)
            && prims.TryGetValue(o.ObjectId, out var p) && p.Kind is not (SdKind.User or SdKind.Mesh or SdKind.Brep or SdKind.Extrude)
            && doc.Objects.FindId(o.ObjectId) is { IsLocked: false, IsHidden: false, Visible: true, Geometry: Brep };
        var selected = UiController.SelectedIds(doc);
        foreach (var group in Original.Nodes)
        {
            if (!group.IsGroup || group.Hidden || group.Operands.Length != 2 || group.ModeAt(0) != FrepMode.Add) continue;
            var a = group.Operands[0];
            var b = group.Operands[1];
            if (!Eligible(a) || !Eligible(b)) continue;
            var inst = instances.FirstOrDefault(i => i.Object == b.ObjectId && i.Path.Contains(group.Id));
            if (inst == null || selected.Count > 0 && !selected.Contains(b.ObjectId.ToString("D")) &&
                !inst.Path.Any(i => selected.Contains(FrepTree.NodeName(i)))) continue;
            var left = (Brep)doc.Objects.FindId(a.ObjectId).Geometry;
            var right = (Brep)doc.Objects.FindId(b.ObjectId).Geometry;
            if (!BoundingBox.Intersection(left.GetBoundingBox(false), right.GetBoundingBox(false)).IsValid) continue;
            double tol = doc.ModelAbsoluteTolerance;
            if (!Rhino.Geometry.Intersect.Intersection.BrepBrep(left, right, tol, out var parts, out _) || parts == null) continue;
            var loops = Curve.JoinCurves(parts, tol * 2);
            foreach (var part in parts) part.Dispose();
            if (loops is [{ IsClosed: true } seam] && seam.DivideByCount(128, true, out var samples) != null && samples.Length > 2)
            {
                if (samples[0] != samples[^1]) samples = [.. samples, samples[0]];
                Guides.Add(new(b.ObjectId, prims[b.ObjectId].Kind, -group.Id, -1, inst.T, samples) { Join = b });
            }
            foreach (var loop in loops) loop.Dispose();
        }
    }

    Result Prompt()
    {
        while (true)
        {
            using var go = new GetOption();
            var radius = new OptionDouble(Radius, 0, double.MaxValue);
            var chain = new OptionToggle(Chain, "No", "Yes");
            go.AcceptNothing(true);
            go.AcceptNumber(true, false);
            go.AcceptCustomMessage(true);
            go.SetCommandPrompt(joinMode ? $"{(union.Count > 0 ? "Union and fillet" : "Fillet")} {joins.Count} Boolean joins. Enter to finish" :
                $"Select edges ({Chosen.Count} selected), drag radius or enter a value. Enter to finish");
            go.AddOptionDouble("Radius", ref radius);
            int objects = joins.Count > 0 && Guides.Count > 0 ? go.AddOption(joinMode ? "ByEdges" : "ByObjects") : -1;
            int all = -1, clear = -1, parallel = -1, top = -1, bottom = -1, vertical = -1, face = -1;
            int region = go.AddOptionList("ByRegion", new[] { "Off", "Sphere", "Box" }, Region);
            if (!joinMode)
            {
                go.AddOptionToggle("ChainEdges", ref chain);
                all = go.AddOption("AllEdges");
                clear = go.AddOption("Clear");
                parallel = go.AddOption("Parallel");
                if ((Last ?? Anchor)?.Kind == SdKind.Box) face = go.AddOption("FaceEdges");
                if (Guides.Any(g => g.Kind is SdKind.Cylinder or SdKind.Cone or SdKind.Extrude))
                {
                    top = go.AddOption("Top");
                    bottom = go.AddOption("Bottom");
                    if (Guides.Any(g => g.Kind == SdKind.Extrude)) vertical = go.AddOption("Vertical");
                }
            }
            switch (go.Get())
            {
                case GetResult.CustomMessage: continue;
                case GetResult.Nothing: return created.Count > 0 ? Result.Success : Result.Cancel;
                case GetResult.Number:
                    if (go.Number() >= 0) Radius = go.Number();
                    break;
                case GetResult.Option:
                    Radius = radius.CurrentValue;
                    Chain = chain.CurrentValue;
                    int index = go.OptionIndex();
                    if (index == objects) joinMode = !joinMode;
                    if (index == all) Chosen.UnionWith(Guides.Select(g => g.Key));
                    if (index == clear) { Chosen.Clear(); Last = null; }
                    if (index == region)
                    {
                        Region = go.Option().CurrentListOptionIndex;
                        if (Region > 0 && Size == 0) { Size = EffectiveSize; Falloff = Size * 0.5; }
                    }
                    if (index == parallel && (Last ?? Anchor) is { Points.Length: 2 } seed)
                    {
                        var axis = seed.Points[1] - seed.Points[0];
                        Chosen.UnionWith(Guides.Where(g => g.Id == seed.Id && g.Points.Length == 2 &&
                            axis.IsParallelTo(g.Points[1] - g.Points[0], 1e-4) != 0).Select(g => g.Key));
                    }
                    if (index == face && (Last ?? Anchor) is { Kind: SdKind.Box } box)
                    {
                        var view = doc.Views.ActiveView.ActiveViewport;
                        var sides = Enumerable.Range(0, 3).Where(i => i != box.Family);
                        var axis = sides.MaxBy(i => Math.Abs(view.CameraDirection * new Vector3d(box.Frame[0,i], box.Frame[1,i], box.Frame[2,i])));
                        if (box.Frame.TryGetInverse(out var inv))
                        {
                            int sign = Math.Sign((inv * box.Mid)[axis]);
                            Chosen.UnionWith(Guides.Where(g => g.Id == box.Id && g.Family != axis &&
                                Math.Sign((inv * g.Mid)[axis]) == sign).Select(g => g.Key));
                        }
                    }
                    if (index == top || index == bottom || index == vertical)
                    {
                        int family = index == top ? 1 : index == bottom ? 0 : 2;
                        Chosen.UnionWith(Guides.Where(g => g.Family == family && g.Kind is SdKind.Cylinder or SdKind.Cone or SdKind.Extrude).Select(g => g.Key));
                    }
                    break;
                default: return Result.Cancel;
            }
            Update();
        }
    }

    public void Update()
    {
        Next = Original;
        created.Clear();
        if (joinMode)
        {
            if (union.Count > 0) Next = Next.Add(FrepOp.Union, 0, union).Tree;
            foreach (var target in joins)
            {
                var bounds = FrepScene.BoundsOf(doc, target);
                var frame = joinFrames.GetValueOrDefault(target, Transform.Identity);
                var at = bounds.IsValid ? bounds.Center : Point3d.Origin;
                JoinGuide ??= (frame, Center ?? frame * at);
                if (Center is { } point && frame.TryGetInverse(out var inv)) at = inv * point;
                Add(target, [FilletPlan.Join], at);
            }
        }
        else
        {
            foreach (var seam in Guides.Where(g => g.Join != null && Chosen.Contains(g.Key)))
                if (seam.Frame.TryGetInverse(out var toLocal))
                    Add(seam.Join!.Value, [FilletPlan.Join], toLocal * (Center ?? seam.Mid));
            foreach (var group in Chosen.Where(k => k.Item2 >= 0).GroupBy(k => k.Item1))
            {
                if (Guides.FirstOrDefault(g => g.Id == group.Key && g.Index >= 0 && Chosen.Contains(g.Key)) is not { } guide || !guide.Frame.TryGetInverse(out var inverse)) continue;
                Add(FrepOperand.Object(group.Key), group.Select(k => k.Item2), inverse * (Center ?? guide.Mid));
            }
        }
        FrepScene.MarkDirty();
        doc.Views.Redraw();
    }

    void Add(FrepOperand target, IEnumerable<int> indices, Point3d center)
    {
        var node = edit;
        if (node == null) (Next, node) = Next.WrapOperand(FrepOp.Fillet, Radius, target);
        double size = EffectiveSize;
        double falloff = Size > 0 ? Falloff : size * 0.5;
        ImmutableArray<double> data = [0, Region, center.X, center.Y, center.Z, size, falloff, .. indices.Order().Select(i => (double)i)];
        Next = Next.Edit(node.Id, n => n with { K = Radius, Params = data });
        created.Add(node.Id);
    }
}
