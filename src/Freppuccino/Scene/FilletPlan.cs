using System.Runtime.CompilerServices;
using Freppuccino.Csg;
using Freppuccino.Meshing;

namespace Freppuccino.Scene;

internal static class FilletPlan
{
    public const int Header = 7;
    public const int Join = -1;

    public static FrepOperand Target(FrepTree tree, FrepOperand operand)
    {
        while (operand.IsNode && tree.Find(operand.NodeId) is { Op: FrepOp.Fillet, Operands.Length: 1 } wrapper)
            operand = wrapper.Operands[0];
        return operand;
    }

    public static IEnumerable<int> Edges(FrepNode node) => node.Params.IsDefault ? [] : node.Params.Skip(Header).Select(x => (int)x);

    public static double Limit(SdPrimitive p, IEnumerable<int> edges)
    {
        double limit = double.MaxValue;
        foreach (int i in edges)
        {
            if (p.Kind == SdKind.Box && i is >= 0 and < 12)
            {
                int axis = i / 4;
                limit = Math.Min(limit, Math.Min(p.P[(axis+1)%3], p.P[(axis+2)%3]));
            }
            if (p.Kind is SdKind.Cylinder or SdKind.Cone && i is 0 or 1)
            {
                double top = p.Kind == SdKind.Cone ? p.P.Z : p.P.Y;
                double m = (i == 0 ? -1 : 1) * (top - p.P.Y) / (2 * p.P.X);
                double hyp = Math.Sqrt(1 + m*m);
                double max = Math.Min(p.P.X / (1 + Math.Max(0, m / hyp)), (i == 0 ? p.P.Y : top) / (hyp + m));
                limit = Math.Min(limit, max);
            }
        }
        return limit == double.MaxValue ? 0 : limit;
    }

    readonly record struct Segment(V4 Start, V4 Axis, V4 Bisector)
    {
        public V3 Center => Start.Xyz + Axis.Xyz * (0.5 * Start.W);
    }

    static List<V4> IndexSegments(List<V4> rows)
    {
        if (rows.Count <= 48) return rows;
        var segments = new Segment[rows.Count / 3];
        for (int i = 0; i < segments.Length; i++)
            segments[i] = new(rows[3*i], rows[3*i+1], rows[3*i+2]);
        var result = new List<V4>();
        void Visit(int start, int count)
        {
            if (count <= 8)
            {
                for (int i = start; i < start + count; i++)
                {
                    var seg = segments[i];
                    result.Add(seg.Start);
                    result.Add(seg.Axis);
                    result.Add(seg.Bisector);
                }
                return;
            }
            var lo = segments[start].Start.Xyz;
            var hi = lo;
            double reach = 0;
            void Grow(V3 v)
            {
                lo = new(Math.Min(lo.X,v.X), Math.Min(lo.Y,v.Y), Math.Min(lo.Z,v.Z));
                hi = new(Math.Max(hi.X,v.X), Math.Max(hi.Y,v.Y), Math.Max(hi.Z,v.Z));
            }
            for (int i = start; i < start + count; i++)
            {
                var seg = segments[i];
                Grow(seg.Start.Xyz);
                Grow(seg.Start.Xyz + seg.Axis.Xyz * seg.Start.W);
                reach = Math.Max(reach, 2 / Math.Abs(seg.Bisector.W));
            }
            var size = hi - lo;
            double Key(Segment s) => size.X >= size.Y && size.X >= size.Z ? s.Center.X : size.Y >= size.Z ? s.Center.Y : s.Center.Z;
            Array.Sort(segments, start, count, Comparer<Segment>.Create((a,b) => Key(a).CompareTo(Key(b))));
            int at = result.Count;
            result.Add(default);
            result.Add(new(hi.X, hi.Y, hi.Z, reach));
            result.Add(default);
            Visit(start, count / 2);
            Visit(start + count / 2, count - count / 2);
            result[at] = new(lo.X, lo.Y, lo.Z, at - result.Count);
        }
        Visit(0, segments.Length);
        return result;
    }

    sealed class FrameCache
    {
        int[] selection = [];
        List<V4> packed = [];

        public List<V4> Get(FilletEdge[] edges, HashSet<int> selected)
        {
            lock (this)
            {
                if (selected.Count == selection.Length && selection.All(selected.Contains)) return packed;
                selection = selected.Order().ToArray();
                var frames = new List<V4>();
                foreach (int i in selection)
                    if ((uint)i < edges.Length) frames.AddRange(edges[i].Frames);
                return packed = IndexSegments(frames);
            }
        }
    }

    static readonly ConditionalWeakTable<FilletEdge[], FrameCache> frameCache = new();

    public static Dictionary<FrepOperand, FilletField> Build(FrepTree tree, IReadOnlyList<SdPrimitive> prims, IReadOnlyList<Guid> ids)
    {
        var rows = new Dictionary<FrepOperand, List<V4>>();
        foreach (var node in tree.Nodes)
        {
            if (node.Op != FrepOp.Fillet || node.Hidden || node.Param(0) != 0 || node.Operands.Length != 1) continue;
            var selected = Edges(node).ToHashSet();
            bool join = selected.Contains(Join);
            var target = join ? FrepOperand.Node(node.Id) : Target(tree, node.Operands[0]);
            if (!rows.TryGetValue(target, out var list)) rows.Add(target, list = []);
            var frames = new List<V4>();
            int mask = 0;
            if (!join)
            {
                int index = 0;
                while (index < ids.Count && ids[index] != target.ObjectId) index++;
                if (index == ids.Count) continue;
                var p = prims[index];
                if (p.Kind is SdKind.Box or SdKind.Cylinder or SdKind.Cone)
                {
                    foreach (var bit in selected) if (bit is >= 0 and < 12) mask |= 1 << bit;
                }
                else
                {
                    var edges = FilletEdge.For(p);
                    if (p.Kind == SdKind.Extrude)
                        for (int side = 0; side < 2; side++)
                        {
                            var rim = Enumerable.Range(0, edges.Length).Where(i => edges[i].Family == side).ToList();
                            if (rim.Count > 0 && rim.All(selected.Contains))
                            {
                                mask |= 1 << side;
                                selected.ExceptWith(rim);
                            }
                        }
                    frames = frameCache.GetValue(edges, _ => new FrameCache()).Get(edges, selected);
                    mask |= frames.Count / 3 << 2;
                }
            }
            var region = node.Param(1);
            list.Add(new(Math.Max(0, node.K), mask, region, node.Param(6)));
            list.Add(new(node.Param(2), node.Param(3), node.Param(4), region > 0 ? node.Param(5) : 0));
            list.AddRange(frames);
        }
        return rows.Where(x => x.Value.Count != 0).ToDictionary(x => x.Key, x => new FilletField(x.Value.ToArray()));
    }
}
