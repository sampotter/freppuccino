using System.Text.Json.Nodes;
using Freppuccino.Extrude;
using Freppuccino.Scene;
using Rhino;
using Rhino.Geometry;

namespace Freppuccino.Ai;

public static partial class AiTools
{
    static JsonNode ExtrudeProfile(RhinoDoc doc, JsonObject args)
    {
        double tol = doc.ModelAbsoluteTolerance;
        var curves = new List<Curve>();
        Vector3d? direction = null;
        if (args["curves"] is JsonArray ids && ids.Count > 0)
        {
            foreach (var n in ids)
            {
                var s = n is JsonValue v && v.TryGetValue<string>(out var text) ? text : "";
                if (!Guid.TryParse(s, out var id) || doc.Objects.FindId(id)?.Geometry is not Curve c)
                    throw new AiToolException($"'{s}' is not the id of a curve object");
                curves.Add(c.DuplicateCurve());
            }
        }
        else if (args["loops"] is JsonArray loops && loops.Count > 0)
        {
            var origin = args.ContainsKey("origin") ? new Point3d(AiShapes.Vec(args, "origin")) : Point3d.Origin;
            var normal = args.ContainsKey("normal") ? AiShapes.Vec(args, "normal") : Vector3d.ZAxis;
            if (!normal.Unitize()) throw new AiToolException("'normal' must not be a zero vector");
            var plane = new Plane(origin, normal);
            if (args.ContainsKey("x_axis"))
            {
                var x = AiShapes.Vec(args, "x_axis");
                x -= normal * (x * normal);
                if (!x.Unitize()) throw new AiToolException("'x_axis' must not be parallel to 'normal'");
                plane = new Plane(origin, x, Vector3d.CrossProduct(normal, x));
            }
            foreach (var loop in loops) curves.Add(LoopCurve(loop as JsonArray ?? throw new AiToolException("each loop must be an array of points"), plane));
            direction = plane.ZAxis;
        }
        else throw new AiToolException("give 'loops' (2D points in the plane) or 'curves' (ids of closed planar curves)");

        var height = AiShapes.Number(args, "height");
        if (!double.IsFinite(height) || height == 0) throw new AiToolException("'height' must be a non-zero number (negative extrudes the other way)");
        bool bothSides = args["both_sides"] is JsonValue b && b.TryGetValue<bool>(out var both) && both;

        ExtrudeInput built;
        try { built = ExtrudeBuilder.Build(curves, height, bothSides, tol, direction); }
        catch (ExtrudeBuildException ex) { throw new AiToolException(ex.Message); }
        var prim = new SdPrimitive(SdKind.Extrude, built.Frame, new Vector3d(built.HalfHeight, 0, 0)) { Profile = built.Profile };
        var name = UniqueName(doc, args["name"]?.GetValue<string>() ?? "extrusion");
        var color = AiShapes.Color(args);
        Guid guid = Guid.Empty;
        Mutate(doc, $"create {name}", () =>
        {
            guid = FrepPrimitives.Add(doc, prim, name, color);
            var attributes = doc.Objects.FindId(guid).Attributes.Duplicate();
            Commands.FExtrudeCommand.WriteAccuracy(attributes, built.Tolerance, built.MaxDeviation);
            attributes.UserDictionary.Set(Commands.FExtrudeCommand.SourceKey, curves.Cast<GeometryBase>());
            doc.Objects.ModifyAttributes(guid, attributes, true);
        });
        return new JsonObject
        {
            ["ref"] = name,
            ["guid"] = guid.ToString("D"),
            ["loops"] = built.Profile.Loops.Count,
            ["segments"] = built.Profile.SegmentCount,
            ["max_deviation"] = Math.Round(built.MaxDeviation, 6),
            ["line_fallback_pieces"] = built.FallbackPieces,
            ["arc_fit_skipped"] = built.ChordRetry,
        };
    }

    static Curve LoopCurve(JsonArray points, Plane plane)
    {
        if (points.Count < 2) throw new AiToolException("a loop needs at least 2 points");
        var pts = new List<(Point2d P, double Bulge)>();
        foreach (var n in points)
        {
            if (n is not JsonArray a || a.Count is not (2 or 3) || a.Any(v => v is not JsonValue))
                throw new AiToolException("loop points are [x, y] or [x, y, bulge]");
            double x = a[0]!.GetValue<double>(), y = a[1]!.GetValue<double>(), bulge = a.Count == 3 ? a[2]!.GetValue<double>() : 0;
            if (!double.IsFinite(x) || !double.IsFinite(y) || !(Math.Abs(bulge) <= 1e6)) throw new AiToolException("loop values must be finite");
            pts.Add((new Point2d(x, y), bulge));
        }
        var poly = new PolyCurve();
        for (int i = 0; i < pts.Count; i++)
        {
            var (a, bulge) = pts[i];
            var bp = pts[(i + 1) % pts.Count].P;
            if (a.DistanceTo(bp) == 0) continue;
            var pa = plane.PointAt(a.X, a.Y);
            var pb = plane.PointAt(bp.X, bp.Y);
            if (bulge == 0)
            {
                poly.Append(new LineCurve(pa, pb));
                continue;
            }
            var chord = bp - a;
            var left = new Vector2d(-chord.Y, chord.X);
            var mid = new Point2d((a.X + bp.X) / 2, (a.Y + bp.Y) / 2) - left * (bulge / 2);
            var arc = new Arc(pa, plane.PointAt(mid.X, mid.Y), pb);
            if (!arc.IsValid) throw new AiToolException($"invalid arc at [{a.X}, {a.Y}]");
            poly.Append(new ArcCurve(arc));
        }
        if (poly.SegmentCount == 0) throw new AiToolException("a loop has no length");
        return poly;
    }
}
