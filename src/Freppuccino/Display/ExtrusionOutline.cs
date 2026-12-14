using System.Runtime.CompilerServices;
using Freppuccino.Extrude;
using Freppuccino.Scene;
using Freppuccino.Sdf;
using Freppuccino.Selection;
using Rhino.Display;
using Rhino.Geometry;

namespace Freppuccino.Display;

sealed class ExtrusionOutline
{
    static readonly ConditionalWeakTable<FrepSceneData, Dictionary<Guid, ExtrusionOutline>> scenes = new();

    readonly Lazy<Rim[]> rims;
    readonly Transform local;
    readonly Dictionary<Transform, (View Key, Curve[] Curves)> last = [];

    readonly record struct View(Transform World, Vector3d Eye, bool Perspective, double Scale, double Angle, bool Wire);

    ExtrusionOutline(SdPrimitive p)
    {
        rims = new(() => p.Profile!.Loops.Select(loop => new Rim(loop)).ToArray());
        var basis = p.Basis ?? SdfBasis.FromPlane(p.Frame);
        var (x, y, z) = basis;
        z *= p.P.X;
        local = new Transform(1)
        {
            M00 = x.X, M01 = y.X, M02 = z.X, M03 = p.Frame.OriginX,
            M10 = x.Y, M11 = y.Y, M12 = z.Y, M13 = p.Frame.OriginY,
            M20 = x.Z, M21 = y.Z, M22 = z.Z, M23 = p.Frame.OriginZ
        };
    }

    static Dictionary<Guid, ExtrusionOutline> Build(FrepSceneData scene)
    {
        var result = new Dictionary<Guid, ExtrusionOutline>();
        for (int i = 0; i < scene.Count; i++)
            if (scene.Primitives[i].Profile != null) result.Add(scene.Ids[i], new ExtrusionOutline(scene.Primitives[i]));
        return result;
    }

    public static Curve[]? Get(FrepSceneData scene, FrepInstance instance, Transform placement, RhinoViewport vp, double angle, bool wire)
    {
        if (!scenes.GetValue(scene, Build).TryGetValue(instance.Object, out var outline)) return null;
        var world = placement * outline.local;
        if (!world.TryGetInverse(out var inverse)) return null;
        bool perspective = vp.IsPerspectiveProjection;
        var view = perspective ? (Vector3d)(inverse * vp.CameraLocation) : -(inverse * vp.CameraDirection);
        if (!vp.GetWorldToScreenScale(world * Point3d.Origin, out double pixels) || !(pixels > 0))
            vp.GetWorldToScreenScale(vp.CameraTarget, out pixels);
        double scale = pixels * Math.Max((world * Vector3d.XAxis).Length, (world * Vector3d.YAxis).Length);
        var key = new View(world, view, perspective, scale, angle, wire);
        if (outline.last.TryGetValue(instance.T, out var cached) && cached.Key == key) return cached.Curves;
        var result = new List<Curve>();
        foreach (var rim in outline.rims.Value) rim.Append(result, key);
        Curve[] curves = [.. result];
        outline.last[instance.T] = (key, curves);
        return curves;
    }

    sealed class Rim
    {
        readonly Span[] spans;

        readonly record struct Span(Point2d Start, Vector2d Chord, double Cos, double Sin, double Sag)
        {
            public Vector2d Tangent(double sign) => new(Cos * Chord.X - sign * Sin * Chord.Y, Cos * Chord.Y + sign * Sin * Chord.X);

            public Point3d PointAt(double t)
            {
                double mid = t * (1 - t);
                double along = t * t + Cos * mid, across = Sin * mid;
                double weight = 1 + 2 * mid * (Cos - 1);
                return new Point3d(Start.X + (along * Chord.X + across * Chord.Y) / weight,
                    Start.Y + (along * Chord.Y - across * Chord.X) / weight, 0);
            }
        }

        public Rim(IReadOnlyList<ProfileSeg> loop)
        {
            spans = new Span[loop.Count];
            for (int i = 0; i < loop.Count; i++)
            {
                var (a, b, bulge) = loop[i];
                double square = bulge * bulge;
                var d = b - a;
                spans[i] = new Span(a, d, (1 - square) / (1 + square), 2 * bulge / (1 + square), d.Length * Math.Abs(bulge) / 2);
            }
        }

        PolylineCurve Edge(double from, double to, Transform placement, double scale)
        {
            const double pixelError = 1.0 / 16;
            var points = new List<Point3d>((int)(to - from) + 2);
            for (int i = (int)from; i < to; i++)
            {
                var span = spans[i];
                double start = Math.Max(0, from - i), end = Math.Min(1, to - i);
                int count = (int)Math.Clamp(Math.Ceiling((end - start) * Math.Sqrt(scale * span.Sag / pixelError)), 1, 1024);
                for (int j = 0; j < count; j++)
                    points.Add(placement * span.PointAt(start + (end - start) * j / count));
                if (to <= i + 1) points.Add(placement * span.PointAt(end));
            }
            return new PolylineCurve(points);
        }

        public void Append(List<Curve> result, View camera)
        {
            var (world, view, perspective, scale, angle, wire) = camera;
            double w = perspective ? 1 : 0;
            var top = world * Transform.Translation(0, 0, 1);
            var bottom = world * Transform.Translation(0, 0, -1);
            double topStart = -1, bottomStart = -1;
            if (!perspective && Math.Abs(view.X) + Math.Abs(view.Y) <= 1e-12 * Math.Abs(view.Z))
            {
                result.Add(Edge(0, spans.Length, view.Z > 0 ? top : bottom, scale));
                return;
            }
            double topFacing = view.Z - w, bottomFacing = -view.Z - w;
            var prev = spans[^1].Tangent(1);
            for (int i = 0; i < spans.Length; i++)
            {
                var s = spans[i];
                var d = s.Chord;
                var start = s.Tangent(-1);
                double x = view.X - w * s.Start.X, y = view.Y - w * s.Start.Y;
                double f0 = start.X * y - start.Y * x;
                double before = prev.X * y - prev.Y * x;
                if (before * f0 <= 0 || (wire && Vector3d.VectorAngle(Normal(prev), Normal(start)) > angle))
                    result.Add(new LineCurve(bottom * new Point3d(s.Start.X, s.Start.Y, 0), top * new Point3d(s.Start.X, s.Start.Y, 0)));
                prev = s.Tangent(1);
                double f1 = d.X * y - d.Y * x;
                double f2 = prev.X * (y - w * d.Y) - prev.Y * (x - w * d.X);
                if (f0 == 0 && f1 == 0 && f2 == 0) { Facing(i, 0); continue; }
                if (f0 >= 0 && f1 >= 0 && f2 >= 0) { Facing(i, 1); continue; }
                if (f0 <= 0 && f1 <= 0 && f2 <= 0) { Facing(i, -1); continue; }

                double a = f0 - 2 * f1 + f2, b = f0 - f1;
                double disc = f1 * f1 - f0 * f2;
                double sign = Math.Sign(f0 == 0 ? f1 : f0);
                Facing(i, sign);
                if (disc <= 0) continue;
                double q = b + Math.CopySign(Math.Sqrt(disc), b);
                double t1 = a == 0 ? double.PositiveInfinity : q / a, t2 = f0 / q;
                if (t2 < t1) (t1, t2) = (t2, t1);
                if (t1 > 0 && t1 < 1)
                {
                    sign = -sign;
                    Tangent(i, t1, sign);
                }
                if (t2 > 0 && t2 < 1) Tangent(i, t2, -sign);
            }
            if (wire) topStart = bottomStart = 0;
            Update(ref topStart, false, spans.Length, top);
            Update(ref bottomStart, false, spans.Length, bottom);

            Vector3d Normal(Vector2d tangent) => Vector3d.CrossProduct(world * new Vector3d(tangent.X, tangent.Y, 0), world * Vector3d.ZAxis);

            void Tangent(int index, double t, double side)
            {
                var p = spans[index].PointAt(t);
                result.Add(new LineCurve(bottom * p, top * p));
                Facing(index + t, side);
            }

            void Facing(double t, double side)
            {
                if (wire) return;
                Update(ref topStart, side * topFacing >= 0, t, top);
                Update(ref bottomStart, side * bottomFacing >= 0, t, bottom);
            }

            void Update(ref double start, bool visible, double t, Transform placement)
            {
                if (visible)
                {
                    if (start < 0) start = t;
                    return;
                }
                if (start < 0) return;
                if (t > start) result.Add(Edge(start, t, placement, scale));
                start = -1;
            }
        }
    }
}
