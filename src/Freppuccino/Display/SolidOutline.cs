using System.Runtime.CompilerServices;
using Freppuccino.Meshing;
using Freppuccino.Scene;
using Rhino.Display;
using Rhino.Geometry;
using Vector3 = System.Numerics.Vector3;

namespace Freppuccino.Display;

sealed class SolidOutline
{
    static readonly ConditionalWeakTable<ConvertedSolid, SolidOutline> cache = new();
    readonly record struct View(Transform World, Vector3 Eye, bool Perspective, bool Wire);
    View last;
    Curve[] curves = [];

    public static Curve[] Get(SdPrimitive p, Transform placement, RhinoViewport vp, bool wire)
    {
        var solid = p.Solid!;
        var world = Transform.PlaneToPlane(Plane.WorldXY, p.Frame);
        if (p.Basis is { } basis) world = FrepPrimitives.FrameToBasis(p.Frame, basis) * world;
        world = placement * world;
        if (!world.TryGetInverse(out var inverse)) return [];
        var eye = vp.IsPerspectiveProjection ? (Vector3d)(inverse * vp.CameraLocation) : -(inverse * vp.CameraDirection);
        var view = new View(world, new Vector3((float)eye.X, (float)eye.Y, (float)eye.Z), vp.IsPerspectiveProjection, wire);
        var outline = cache.GetOrCreateValue(solid);
        if (outline.last != view)
        {
            outline.curves = Compute(solid.Field, view);
            outline.last = view;
        }
        return outline.curves;
    }

    static Curve[] Compute(SolidField field, View view)
    {
        var points = field.Points;
        var paths = new Dictionary<int, List<int>>();
        void Connect(int i, int j)
        {
            if (!paths.TryGetValue(i, out var adjacent)) paths[i] = adjacent = new(2);
            adjacent.Add(j);
        }
        foreach (ref readonly var edge in field.Edges)
        {
            var ray = view.Perspective ? view.Eye - points[edge.A] : view.Eye;
            bool front = Vector3.Dot(ray, edge.Left) > 0;
            bool silhouette = front != (Vector3.Dot(ray, edge.Right) > 0);
            bool crease = (view.Wire || front) && Vector3.Dot(edge.Left, edge.Right) <= 0.966f;
            if (!silhouette && !crease) continue;
            Connect(edge.A, edge.B);
            Connect(edge.B, edge.A);
        }
        var result = new List<Curve>();
        var line = new List<Point3d>();
        foreach (var (start, edges) in paths)
        {
            while (edges.Count != 0)
            {
                line.Clear();
                int i = start;
                while (true)
                {
                    var p = points[i];
                    line.Add(view.World * new Point3d(p.X, p.Y, p.Z));
                    var adjacent = paths[i];
                    if (adjacent.Count == 0) break;
                    int j = adjacent[^1];
                    adjacent.RemoveAt(adjacent.Count - 1);
                    paths[j].Remove(i);
                    i = j;
                }
                result.Add(new PolylineCurve(line));
            }
        }
        return result.ToArray();
    }
}
