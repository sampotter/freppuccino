using System.Runtime.CompilerServices;
using Freppuccino.Extrude;
using Freppuccino.Meshing;
using Rhino.Geometry;

namespace Freppuccino.Scene;

internal sealed record FilletEdge(Point3d[] Points, int Family, V4[] Frames)
{
    static readonly ConditionalWeakTable<object, FilletEdge[]> cache = new();

    sealed class ProfileEdges(ExtrudeProfile profile)
    {
        readonly FilletEdge[] flat = Profile(profile);
        FilletEdge[]? scaled;
        double height;

        public FilletEdge[] At(double h)
        {
            lock (flat)
            {
                if (height == h && scaled != null) return scaled;
                height = h;
                return scaled = flat.Select(e => new FilletEdge(
                    e.Points.Select(v => new Point3d(v.X, v.Y, v.Z * h)).ToArray(), e.Family,
                    e.Frames.Select((v, i) => i % 3 == 0 ? v with { Z = v.Z * h, W = e.Family == 2 ? 2 * h : v.W } : v).ToArray())).ToArray();
            }
        }
    }

    static readonly ConditionalWeakTable<ProfileField, ProfileEdges> profiles = new();

    public static Transform LocalFrame(SdPrimitive p)
    {
        var t = Transform.PlaneToPlane(Plane.WorldXY, p.Frame);
        if (p.Basis is { } basis)
            for (int i = 0; i < 3; i++)
            {
                t[i, 0] = basis.X[i];
                t[i, 1] = basis.Y[i];
                t[i, 2] = basis.Z[i];
            }
        return t;
    }

    public static FilletEdge[] For(SdPrimitive p)
    {
        if (p.Solid is { } solid) return cache.GetValue(solid, _ => Converted(solid));
        if (p.Profile is { } profile)
            return profiles.GetValue(profile.Field, _ => new ProfileEdges(profile)).At(p.P.X);
        if (p.Kind == SdKind.Pyramid) return Pyramid(p.P.X, p.P.Y);
        if (p.Kind == SdKind.User && p.Fn?.Program != null)
            return FromField(p);
        var list = new List<FilletEdge>();
        if (p.Kind == SdKind.Box)
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 4; j++)
                {
                    var a = new Point3d(p.P);
                    a[(i + 1) % 3] *= (j & 1) == 0 ? -1 : 1;
                    a[(i + 2) % 3] *= j < 2 ? -1 : 1;
                    var b = a;
                    a[i] *= -1;
                    list.Add(new([a, b], i, []));
                }
        if (p.Kind is SdKind.Cylinder or SdKind.Cone)
            for (int i = 0; i < 2; i++)
            {
                double r = i == 0 || p.Kind == SdKind.Cylinder ? p.P.Y : p.P.Z;
                double y = i == 0 ? -p.P.X : p.P.X;
                list.Add(new(r <= 0 ? [] : Enumerable.Range(0, 97).Select(j =>
                    new Point3d(r * Math.Cos(j * Math.PI / 48), y, r * Math.Sin(j * Math.PI / 48))).ToArray(), i, []));
            }
        return list.ToArray();
    }

    static void Frame(List<V4> rows, Point3d a, Point3d b, Vector3d n, Vector3d m, bool convex)
    {
        var axis = b - a;
        double length = axis.Length;
        if (!axis.Unitize() || !n.Unitize() || !m.Unitize()) return;
        var bis = n + m;
        double c = bis.Length * 0.5;
        if (c < 0.1 || c > 0.99999) return;
        bis -= (bis * axis) * axis;
        if (!bis.Unitize()) return;
        if (!convex) bis = -bis;
        rows.Add(new(a.X, a.Y, a.Z, length));
        rows.Add(new(axis.X, axis.Y, axis.Z, 0));
        rows.Add(new(bis.X, bis.Y, bis.Z, convex ? c : -c));
    }

    static FilletEdge[] Profile(ExtrudeProfile profile)
    {
        var edges = new List<FilletEdge>();
        foreach (var loop in profile.Loops)
        {
            static Vector3d Tangent(ProfileSeg seg, bool end)
            {
                var t = new Vector3d(seg.B.X - seg.A.X, seg.B.Y - seg.A.Y, 0);
                t.Unitize();
                t.Rotate((end ? 2 : -2) * Math.Atan(seg.Bulge), Vector3d.ZAxis);
                return t;
            }
            int Prev(int i) => (i + loop.Count - 1) % loop.Count;
            var corners = Enumerable.Range(0, loop.Count).Where(i =>
                Tangent(loop[Prev(i)], true) * Tangent(loop[i], false) < 0.996194698).ToArray();
            var first = loop[0];
            var mid = ProfileGeometry.MidPoint(first);
            var right = new Vector2d(first.B.Y - first.A.Y, first.A.X - first.B.X);
            right.Unitize();
            double eps = first.A.DistanceTo(first.B) * 0.0001;
            double sense = profile.Field.Distance(mid.X + eps * right.X, mid.Y + eps * right.Y) > 0 ? 1 : -1;
            Vector3d Normal(Vector3d t) => new(sense * t.Y, -sense * t.X, 0);
            foreach (int i in corners)
            {
                var a = new Point3d(loop[i].A.X, loop[i].A.Y, -1);
                var b = a + 2 * Vector3d.ZAxis;
                var n = Normal(Tangent(loop[Prev(i)], true));
                var m = Normal(Tangent(loop[i], false));
                var rows = new List<V4>();
                Frame(rows, a, b, n, m, sense * Vector3d.CrossProduct(n, m).Z > 0);
                if (rows.Count > 0) edges.Add(new([a,b], 2, rows.ToArray()));
            }
            var starts = corners.Length == 0 ? [0] : corners;
            for (int j = 0; j < starts.Length; j++)
            {
                int from = starts[j], to = starts[(j + 1) % starts.Length];
                if (to <= from) to += loop.Count;
                for (int side = 0; side < 2; side++)
                {
                    double z = side == 0 ? -1 : 1;
                    var points = new List<Point3d>();
                    for (int i = from; i < to; i++)
                    {
                        var seg = loop[i % loop.Count];
                        points.Add(new(seg.A.X, seg.A.Y, z));
                        if (seg.IsLine) continue;
                        var arc = ProfileGeometry.Arc(seg);
                        int count = (int)Math.Ceiling(Math.Abs(arc.Sweep) * 16);
                        var v = new Vector3d(seg.A.X - arc.Center.X, seg.A.Y - arc.Center.Y, 0);
                        for (int k = 1; k < count; k++)
                        {
                            v.Rotate(arc.Sweep / count, Vector3d.ZAxis);
                            points.Add(new(arc.Center.X + v.X, arc.Center.Y + v.Y, z));
                        }
                    }
                    var end = loop[to % loop.Count].A;
                    points.Add(new(end.X, end.Y, z));
                    var rows = new List<V4>();
                    for (int i = 1; i < points.Count; i++)
                        Frame(rows, points[i-1], points[i], Normal(points[i] - points[i-1]), z * Vector3d.ZAxis, true);
                    edges.Add(new(points.ToArray(), side, rows.ToArray()));
                }
            }
        }
        return edges.ToArray();
    }

    static FilletEdge[] Converted(ConvertedSolid solid)
    {
        using var source = solid.Proxy(Plane.WorldXY);
        if (source is Mesh mesh) return Sharp(mesh);
        if (source is not Brep brep) return [];
        var edges = new List<FilletEdge>();
        foreach (var edge in brep.Edges)
        {
            var faces = edge.AdjacentFaces();
            if (faces.Length != 2 || faces[0] == faces[1]) continue;
            int count = edge.IsLinear() ? 1 : 64;
            var points = Enumerable.Range(0, count + 1).Select(i => edge.PointAt(edge.Domain.ParameterAt((double)i / count))).ToArray();
            var rows = new List<V4>();
            for (int i = 0; i < count; i++)
            {
                var p = edge.PointAt(edge.Domain.ParameterAt((i + 0.5) / count));
                Vector3d Normal(int f)
                {
                    var face = brep.Faces[f];
                    if (!face.ClosestPoint(p, out var u, out var v)) return Vector3d.Zero;
                    return face.NormalAt(u, v) * (face.OrientationIsReversed ? -1 : 1);
                }
                var n = Normal(faces[0]);
                var m = Normal(faces[1]);
                if (n * m > 0.99985) continue;
                var side = n - m;
                side.Unitize();
                var probe = p + side * (solid.Half.Length * 0.0001);
                bool convex = solid.Field.Distance(new((float)probe.X, (float)probe.Y, (float)probe.Z)) > 0;
                Frame(rows, points[i], points[i+1], n, m, convex);
            }
            if (rows.Count > 0) edges.Add(new(points, 0, rows.ToArray()));
        }
        return edges.ToArray();
    }

    static FilletEdge[] Pyramid(double height, double side)
    {
        double b = side / 2;
        Point3d[] corners = [new(-b, 0, -b), new(b, 0, -b), new(b, 0, b), new(-b, 0, b)];
        var apex = new Point3d(0, height, 0);
        Vector3d[] normals = [new(0,b,-height), new(height,b,0), new(0,b,height), new(-height,b,0)];
        var edges = new List<FilletEdge>();
        for (int i = 0; i < 4; i++)
        {
            var rows = new List<V4>();
            var a = corners[i];
            var next = corners[(i + 1) % 4];
            Frame(rows, a, next, normals[i], -Vector3d.YAxis, true);
            edges.Add(new([a, next], 0, rows.ToArray()));
            rows.Clear();
            Frame(rows, a, apex, normals[i], normals[(i + 3) % 4], true);
            edges.Add(new([a, apex], 1, rows.ToArray()));
        }
        return edges.ToArray();
    }

    static readonly Dictionary<(Vector3d, string), FilletEdge[]> samples = [];

    static FilletEdge[] FromField(SdPrimitive p)
    {
        var key = (p.P, p.Fn!.Program!.Hash + "/" + p.Fn.L + "/" + string.Join("/", p.Fn.Values));
        if (samples.TryGetValue(key, out var cached)) return cached;
        var result = DualContour.Mesh(FrepFieldBuilder.Single(p with { Frame = Plane.WorldXY, Basis = null }), 48);
        using var mesh = new Mesh();
        foreach (var v in result.Vertices) mesh.Vertices.Add(v.X, v.Y, v.Z);
        for (int i = 0; i < result.Triangles.Count; i += 3)
            mesh.Faces.AddFace(result.Triangles[i], result.Triangles[i+1], result.Triangles[i+2]);
        if (samples.Count > 8) samples.Clear();
        return samples[key] = Sharp(mesh);
    }

    static FilletEdge[] Sharp(Mesh mesh)
    {
        if (mesh.SolidOrientation() < 0) mesh.Flip(true, true, true);
        mesh.FaceNormals.ComputeFaceNormals();
        var edges = new List<FilletEdge>();
        var topology = mesh.TopologyEdges;
        for (int i = 0; i < topology.Count; i++)
        {
            var pair = topology.GetConnectedFaces(i);
            if (pair.Length != 2) continue;
            var n = (Vector3d)mesh.FaceNormals[pair[0]];
            var m = (Vector3d)mesh.FaceNormals[pair[1]];
            if (n * m > 0.93969262) continue;
            var line = topology.EdgeLine(i);
            var rows = new List<V4>();
            Frame(rows, line.From, line.To, n, m, (mesh.Faces.GetFaceCenter(pair[1]) - line.From) * n < 0);
            if (rows.Count != 0) edges.Add(new([line.From,line.To], 0, rows.ToArray()));
        }
        var incident = new Dictionary<Point3d, List<int>>();
        for (int i = 0; i < edges.Count; i++)
            foreach (var pt in edges[i].Points)
            {
                if (!incident.TryGetValue(pt, out var list)) incident.Add(pt, list = []);
                list.Add(i);
            }
        var merged = new List<FilletEdge>();
        var used = new HashSet<int>();
        for (int i = 0; i < edges.Count; i++)
        {
            if (!used.Add(i)) continue;
            var seed = edges[i];
            var axis = seed.Frames[1].Xyz;
            var bis = seed.Frames[2];
            Point3d Extend(Point3d pt)
            {
                int current = i;
                while (incident[pt] is [var first, var second])
                {
                    int j = first == current ? second : first;
                    var next = edges[j];
                    if (used.Contains(j) || Math.Abs(V3.Dot(axis, next.Frames[1].Xyz)) < 0.99999
                        || V3.Dot(bis.Xyz, next.Frames[2].Xyz) < 0.99999 || Math.Abs(bis.W - next.Frames[2].W) > 0.001) break;
                    pt = next.Points[0] == pt ? next.Points[1] : next.Points[0];
                    used.Add(j);
                    current = j;
                }
                return pt;
            }
            var a = Extend(seed.Points[0]);
            var b = Extend(seed.Points[1]);
            var line = new Line(a, b);
            var t = line.UnitTangent;
            merged.Add(new([a, b], 0, [new(a.X,a.Y,a.Z,line.Length), new(t.X,t.Y,t.Z,0), bis]));
        }
        return merged.ToArray();
    }
}
