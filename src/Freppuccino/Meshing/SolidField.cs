using System.Numerics;
using static System.Numerics.Vector3;

namespace Freppuccino.Meshing;

public sealed class SolidField
{
    readonly record struct Face(Vector3 A, Vector3 B, Vector3 C, Vector3 Normal,
        Vector3 Na, Vector3 Nb, Vector3 Nc, Vector3 Nab, Vector3 Nbc, Vector3 Nca)
    {
        public Vector3 Center => (A + B + C) / 3;

        public void Query(Vector3 p, ref float best, ref bool inside)
        {
            var pa = p - A;
            float plane = Dot(pa, Normal);
            if (plane * plane >= best) return;
            var ab = B - A;
            var ac = C - A;
            var pb = p - B;
            var pc = p - C;
            float d1 = Dot(ab, pa), d2 = Dot(ac, pa);
            float d3 = Dot(ab, pb), d4 = Dot(ac, pb);
            float d5 = Dot(ab, pc), d6 = Dot(ac, pc);
            Vector3 delta, normal;
            if (d1 <= 0 && d2 <= 0) (delta, normal) = (pa, Na);
            else if (d3 >= 0 && d4 <= d3) (delta, normal) = (pb, Nb);
            else if (d6 >= 0 && d5 <= d6) (delta, normal) = (pc, Nc);
            else if (d1 >= 0 && d3 <= 0 && Dot(Cross(ab, pa), Normal) <= 0)
                (delta, normal) = (pa - ab * (d1 / ab.LengthSquared()), Nab);
            else if (d2 >= 0 && d6 <= 0 && Dot(Cross(pa, ac), Normal) <= 0)
                (delta, normal) = (pa - ac * (d2 / ac.LengthSquared()), Nca);
            else if (d4 >= d3 && d5 >= d6 && Dot(Cross(C - B, pb), Normal) <= 0)
            {
                var bc = C - B;
                (delta, normal) = (pb - bc * (Dot(bc, pb) / bc.LengthSquared()), Nbc);
            }
            else
            {
                best = plane * plane;
                inside = plane < 0;
                return;
            }
            float d = delta.LengthSquared();
            if (d >= best) return;
            best = d;
            inside = Dot(delta, normal) < 0;
        }
    }

    readonly record struct Node(Vector3 Min, Vector3 Max, int Index, int Count)
    {
        public float Lower(Vector3 p) => Vector3.Max(Vector3.Max(Min - p, p - Max), Zero).LengthSquared();
    }

    public readonly record struct Edge(int A, int B, Vector3 Left, Vector3 Right);
    public ReadOnlySpan<Edge> Edges => edges;
    public ReadOnlySpan<Vector3> Points => points;
    readonly Edge[] edges;
    readonly Vector3[] points;
    readonly Face[] faces;
    readonly Node[] nodes;
    int used = 1;
    public int TriangleCount => faces.Length;

    public SolidField(Vector3[] points, int[] indices)
    {
        var corners = new Vector3[points.Length];
        var edges = new Dictionary<(int, int), Vector3>(indices.Length);
        var normals = new Vector3[indices.Length / 3];
        void Corner(int i, int j, int k, Vector3 n)
        {
            var u = points[j] - points[i];
            var v = points[k] - points[i];
            corners[i] += n * MathF.Atan2(Cross(u, v).Length(), Dot(u, v));
            if (!edges.TryAdd((i, j), n)) throw new ArgumentException("Non-manifold or inconsistently oriented tessellation");
        }
        for (int t = 0; t < indices.Length; t += 3)
        {
            int i = indices[t], j = indices[t + 1], k = indices[t + 2];
            var n = Normalize(Cross(points[j] - points[i], points[k] - points[i]));
            if (!float.IsFinite(n.LengthSquared())) throw new ArgumentException("Degenerate triangle in tessellation");
            normals[t / 3] = n;
            Corner(i, j, k, n);
            Corner(j, k, i, n);
            Corner(k, i, j, n);
        }
        Vector3 Adjacent(int i, int j) => edges.TryGetValue((j, i), out var n) ? n :
            throw new ArgumentException("Open tessellation");
        faces = new Face[normals.Length];
        for (int t = 0; t < indices.Length; t += 3)
        {
            int i = indices[t], j = indices[t + 1], k = indices[t + 2];
            var n = normals[t / 3];
            faces[t / 3] = new Face(points[i], points[j], points[k], n, corners[i], corners[j], corners[k],
                n + Adjacent(i, j), n + Adjacent(j, k), n + Adjacent(k, i));
        }
        this.points = points;
        var visible = new List<Edge>();
        foreach (var ((i, j), left) in edges)
        {
            if (i > j) continue;
            var right = Adjacent(i, j);
            if ((left - right).LengthSquared() > 1e-12f) visible.Add(new(i, j, left, right));
        }
        this.edges = visible.ToArray();
        nodes = new Node[2 * faces.Length];
        Build(0, 0, faces.Length);
        Array.Resize(ref nodes, used);
    }

    void Build(int node, int start, int count)
    {
        var lo = new Vector3(float.PositiveInfinity);
        var hi = -lo;
        for (int i = start; i < start + count; i++)
        {
            ref readonly var f = ref faces[i];
            lo = Min(lo, Min(f.A, Min(f.B, f.C)));
            hi = Max(hi, Max(f.A, Max(f.B, f.C)));
        }
        if (count <= 6)
        {
            nodes[node] = new(lo, hi, start, count);
            return;
        }
        var size = hi - lo;
        int axis = size.X > size.Y ? (size.X > size.Z ? 0 : 2) : (size.Y > size.Z ? 1 : 2);
        float mid = (lo[axis] + hi[axis]) * 0.5f;
        int split = start;
        for (int i = start; i < start + count; i++)
            if (faces[i].Center[axis] < mid)
            {
                (faces[i], faces[split]) = (faces[split], faces[i]);
                split++;
            }
        int left = split - start;
        if (Math.Min(left, count - left) < Math.Max(1, count / 16)) left = count / 2;
        int child = used;
        used += 2;
        nodes[node] = new(lo, hi, child, 0);
        Build(child, start, left);
        Build(child + 1, start + left, count - left);
    }

    public float Distance(Vector3 p)
    {
        float best = float.PositiveInfinity;
        bool inside = false;
        Visit(0, p, ref best, ref inside);
        return (inside ? -1 : 1) * MathF.Sqrt(best);
    }

    void Visit(int index, Vector3 p, ref float best, ref bool inside)
    {
        ref readonly var n = ref nodes[index];
        int i = n.Index;
        if (n.Count > 0)
        {
            for (int j = i; j < i + n.Count; j++) faces[j].Query(p, ref best, ref inside);
            return;
        }
        float a = nodes[i].Lower(p), b = nodes[i + 1].Lower(p);
        int first = a < b ? i : i + 1;
        if (MathF.Min(a, b) < best) Visit(first, p, ref best, ref inside);
        if (MathF.Max(a, b) < best) Visit(a < b ? i + 1 : i, p, ref best, ref inside);
    }
}
