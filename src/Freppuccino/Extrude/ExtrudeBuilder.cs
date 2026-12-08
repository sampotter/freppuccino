using Rhino;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;

namespace Freppuccino.Extrude;

public sealed record ExtrudeInput(Plane Frame, double HalfHeight, ExtrudeProfile Profile, double MaxDeviation, IReadOnlyList<Curve> Loops);

public sealed class ExtrudeBuildException(string message) : Exception(message);

public static class ExtrudeBuilder
{
    const double MaxArcSweep = 0.9 * Math.PI;

    public static Plane CurvesPlane(IReadOnlyList<Curve> curves, double tol)
    {
        Plane plane = Plane.Unset;
        foreach (var c in curves)
            if (c.TryGetPlane(out var p, tol)) { plane = p; break; }
        if (!plane.IsValid)
        {
            var pts = new List<Point3d>();
            foreach (var c in curves)
                foreach (var t in c.DivideByCount(32, true) ?? []) pts.Add(c.PointAt(t));
            if (Plane.FitPlaneToPoints(pts, out var fit) == PlaneFitResult.Success) plane = fit;
        }
        if (!plane.IsValid) throw new ExtrudeBuildException("the curves don't span a plane");
        foreach (var c in curves)
            foreach (var t in c.DivideByCount(64, true) ?? [c.Domain.Min])
                if (Math.Abs(plane.DistanceTo(c.PointAt(t))) > tol)
                    throw new ExtrudeBuildException($"curve at {Fmt(c.PointAtStart)} is not in the plane of the others");
        return plane;
    }

    static string Fmt(Point3d p) => $"({p.X:0.###}, {p.Y:0.###}, {p.Z:0.###})";

    public static List<Curve> ClosedLoops(IReadOnlyList<Curve> curves, Plane plane, double tol)
    {
        var joined = Curve.JoinCurves(curves, tol, false);
        var loops = new List<Curve>();
        foreach (var c in joined)
        {
            if (!c.IsClosed)
            {
                if (c.PointAtStart.DistanceTo(c.PointAtEnd) <= tol && c.MakeClosed(tol)) { }
                else throw new ExtrudeBuildException($"the curves don't close: open end at {Fmt(c.PointAtStart)} and {Fmt(c.PointAtEnd)}");
            }
            var projected = Curve.ProjectToPlane(c, plane);
            if (projected == null) throw new ExtrudeBuildException($"curve at {Fmt(c.PointAtStart)} can't be projected to the profile plane");
            loops.Add(projected);
        }
        if (loops.Count == 0) throw new ExtrudeBuildException("no closed curves");
        return loops;
    }

    public static List<(Curve Curve, bool Hole)> EvenOddRegions(List<Curve> loops, Plane plane, double tol)
    {
        bool crossing = false;
        for (int i = 0; i < loops.Count && !crossing; i++)
        {
            var self = Intersection.CurveSelf(loops[i], tol);
            if (self != null && self.Count > 0) throw new ExtrudeBuildException($"curve at {Fmt(self[0].PointA)} intersects itself");
            for (int j = i + 1; j < loops.Count && !crossing; j++)
            {
                var x = Intersection.CurveCurve(loops[i], loops[j], tol, tol);
                if (x != null && x.Count > 0) crossing = true;
            }
        }
        if (!crossing) return NestedRegions(loops, plane, tol);

        var regions = Curve.CreateBooleanRegions(loops, plane, false, tol);
        if (regions == null || regions.RegionCount == 0) throw new ExtrudeBuildException("the overlapping curves don't form regions");
        var result = new List<(Curve, bool)>();
        for (int r = 0; r < regions.RegionCount; r++)
        {
            var curves = regions.RegionCurves(r);
            if (curves == null || curves.Length == 0) continue;
            var faces = Brep.CreatePlanarBreps(curves, tol);
            if (faces == null || faces.Length == 0) continue;
            if (!InteriorPoint(faces[0], out var sample)) continue;
            int inside = loops.Count(l => l.Contains(sample, plane, tol) == PointContainment.Inside);
            if (inside % 2 == 0) continue;
            var ordered = curves.OrderByDescending(c => AreaOf(c, plane)).ToList();
            result.Add((ordered[0], false));
            foreach (var c in ordered.Skip(1)) result.Add((c, true));
        }
        if (result.Count == 0) throw new ExtrudeBuildException("the even-odd fill of the curves is empty");
        return result;
    }

    static bool InteriorPoint(Brep brep, out Point3d p)
    {
        p = Point3d.Unset;
        var face = brep.Faces[0];
        var du = face.Domain(0);
        var dv = face.Domain(1);
        for (int n = 2; n <= 64; n *= 2)
            for (int i = 1; i < n; i += 2)
                for (int j = 1; j < n; j += 2)
                {
                    double u = du.ParameterAt(i / (double)n), v = dv.ParameterAt(j / (double)n);
                    if (face.IsPointOnFace(u, v) == PointFaceRelation.Interior)
                    {
                        p = face.PointAt(u, v);
                        return true;
                    }
                }
        return false;
    }

    static double AreaOf(Curve c, Plane plane)
    {
        var amp = AreaMassProperties.Compute(c);
        return amp?.Area ?? 0;
    }

    static List<(Curve, bool)> NestedRegions(List<Curve> loops, Plane plane, double tol)
    {
        var result = new List<(Curve, bool)>();
        foreach (var c in loops)
        {
            var probe = c.PointAtStart;
            int depth = loops.Count(o => !ReferenceEquals(o, c) && o.Contains(probe, plane, tol) == PointContainment.Inside);
            result.Add((c, depth % 2 == 1));
        }
        return result;
    }

    public static ExtrudeInput Build(IReadOnlyList<Curve> input, double height, bool bothSides, double tol, Vector3d? direction = null)
    {
        if (input.Count == 0) throw new ExtrudeBuildException("no curves");
        var plane = CurvesPlane(input, tol);
        if (direction is { } dir && dir * plane.ZAxis < 0) plane.Flip();
        var loops = ClosedLoops(input, plane, tol);
        var regions = EvenOddRegions(loops, plane, tol);

        var bbox = BoundingBox.Empty;
        foreach (var (c, _) in regions) bbox.Union(c.GetBoundingBox(plane));
        var centerLocal = bbox.Center;
        var baseCenter = plane.PointAt(centerLocal.X, centerLocal.Y);

        double h = Math.Abs(height);
        var up = plane.ZAxis * Math.Sign(height == 0 ? 1 : height);
        var origin = bothSides ? baseCenter : baseCenter + up * (h / 2);
        double half = bothSides ? h : h / 2;
        var yAxis = height < 0 ? -plane.YAxis : plane.YAxis;
        var frame = new Plane(origin, plane.XAxis, yAxis);

        var profileLoops = new List<IReadOnlyList<ProfileSeg>>();
        var worldLoops = new List<Curve>();
        double maxDev = 0;
        foreach (var (curve, hole) in regions)
        {
            var c = curve.DuplicateCurve();
            var orient = c.ClosedCurveOrientation(frame);
            bool wantCcw = !hole;
            if ((orient == CurveOrientation.Clockwise && wantCcw) || (orient == CurveOrientation.CounterClockwise && !wantCcw)) c.Reverse();
            var segs = ToSegments(c, frame, tol, out var dev);
            maxDev = Math.Max(maxDev, dev);
            profileLoops.Add(segs);
            worldLoops.Add(ProfileGeometry.LoopCurve(segs, frame));
        }
        var profile = new ExtrudeProfile(profileLoops);
        return new ExtrudeInput(frame, half, profile, maxDev, worldLoops);
    }

    static List<ProfileSeg> ToSegments(Curve c, Plane frame, double tol, out double deviation)
    {
        var pieces = new List<Curve>();
        foreach (var piece in Explode(c))
        {
            if (piece.IsLinear(tol * 1e-3) || piece.TryGetArc(frame, out _, tol * 1e-3) || piece.TryGetPolyline(out _))
            {
                pieces.Add(piece);
                continue;
            }
            pieces.AddRange(Fit(piece, tol));
        }
        var segs = new List<ProfileSeg>();
        foreach (var p in pieces) AddPiece(p, frame, tol, segs);
        if (segs.Count == 0) throw new ExtrudeBuildException($"curve at {Fmt(c.PointAtStart)} is too small");
        for (int i = 0; i < segs.Count; i++)
        {
            var next = segs[(i + 1) % segs.Count];
            segs[i] = segs[i] with { B = next.A };
        }
        deviation = Deviation(c, segs, frame);
        if (deviation > tol * 1.0001) throw new ExtrudeBuildException($"curve at {Fmt(c.PointAtStart)} could not be fitted within tolerance {tol} (deviation {deviation:G3})");
        return segs;
    }

    static IEnumerable<Curve> Explode(Curve c)
    {
        if (c is PolyCurve pc)
        {
            pc.RemoveNesting();
            foreach (var s in pc.Explode()) yield return s;
            yield break;
        }
        if (c is PolylineCurve pl)
        {
            for (int i = 0; i < pl.PointCount - 1; i++)
                if (pl.Point(i).DistanceTo(pl.Point(i + 1)) > 0) yield return new LineCurve(pl.Point(i), pl.Point(i + 1));
            yield break;
        }
        if (c is NurbsCurve nc && nc.SpanCount > 1 && !nc.IsArc() && !nc.TryGetPolyline(out _))
        {
            var kinks = new List<double>();
            double t0 = nc.Domain.Min;
            while (nc.GetNextDiscontinuity(Continuity.G1_continuous, t0, nc.Domain.Max, out var t))
            {
                kinks.Add(t);
                t0 = t;
            }
            if (kinks.Count > 0)
            {
                var parts = nc.Split(kinks);
                if (parts != null)
                {
                    foreach (var part in parts) yield return part;
                    yield break;
                }
            }
        }
        yield return c;
    }

    static IEnumerable<Curve> Fit(Curve piece, double tol)
    {
        double t = tol * 0.5;
        for (int attempt = 0; attempt < 8; attempt++, t *= 0.5)
        {
            var fitted = piece.ToArcsAndLines(t, RhinoMath.ToRadians(2), 0, 0);
            if (fitted == null) break;
            var parts = fitted.Explode();
            if (MaxDistance(piece, parts) <= tol * 0.9) return parts;
        }
        var poly = piece.ToPolyline(0, 0, RhinoMath.ToRadians(1), 0, 0, tol * 0.25, 0, 0, true);
        if (poly != null && poly.TryGetPolyline(out var line))
        {
            var lines = new List<Curve>();
            for (int i = 0; i < line.Count - 1; i++) lines.Add(new LineCurve(line[i], line[i + 1]));
            return lines;
        }
        throw new ExtrudeBuildException($"curve at {Fmt(piece.PointAtStart)} could not be converted to lines and arcs");
    }

    static double MaxDistance(Curve source, Curve[] parts)
    {
        double max = 0;
        foreach (var part in parts)
            foreach (var t in part.DivideByCount(16, true) ?? [])
            {
                var p = part.PointAt(t);
                if (source.ClosestPoint(p, out var s)) max = Math.Max(max, p.DistanceTo(source.PointAt(s)));
            }
        int n = Math.Max(64, parts.Length * 8);
        foreach (var t in source.DivideByCount(n, true) ?? [])
        {
            var p = source.PointAt(t);
            double best = double.MaxValue;
            foreach (var part in parts)
                if (part.ClosestPoint(p, out var s)) best = Math.Min(best, p.DistanceTo(part.PointAt(s)));
            max = Math.Max(max, best);
        }
        return max;
    }

    static void AddPiece(Curve piece, Plane frame, double tol, List<ProfileSeg> segs)
    {
        Point2d L(Point3d p)
        {
            frame.ClosestParameter(p, out var u, out var v);
            return new Point2d(u, v);
        }
        if (piece.TryGetPolyline(out var pl) && pl.Count >= 2 && !piece.TryGetArc(frame, out _, tol * 1e-3))
        {
            for (int i = 0; i < pl.Count - 1; i++)
                if (pl[i].DistanceTo(pl[i + 1]) > tol * 1e-3) segs.Add(new ProfileSeg(L(pl[i]), L(pl[i + 1]), 0));
            return;
        }
        if (piece.TryGetArc(frame, out var arc, tol * 1e-3) && arc.IsValid)
        {
            var a = L(piece.PointAtStart);
            var b = L(piece.PointAtEnd);
            var c = L(arc.Center);
            double r = (a - c).Length;
            double sweep;
            if (piece.IsClosed)
            {
                b = a;
                sweep = piece.ClosedCurveOrientation(frame) == CurveOrientation.Clockwise ? -2 * Math.PI : 2 * Math.PI;
            }
            else
            {
                var m = L(piece.PointAt(piece.Domain.Mid));
                double cross = (m.X - a.X) * (b.Y - a.Y) - (m.Y - a.Y) * (b.X - a.X);
                double ta = Math.Atan2(a.Y - c.Y, a.X - c.X), tb = Math.Atan2(b.Y - c.Y, b.X - c.X);
                double ccw = tb - ta;
                while (ccw <= 0) ccw += 2 * Math.PI;
                while (ccw > 2 * Math.PI) ccw -= 2 * Math.PI;
                sweep = cross > 0 ? ccw : ccw - 2 * Math.PI;
            }
            int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / MaxArcSweep));
            double t0 = Math.Atan2(a.Y - c.Y, a.X - c.X);
            var prev = a;
            for (int i = 1; i <= n; i++)
            {
                double ang = t0 + sweep * i / n;
                var next = i == n ? b : new Point2d(c.X + r * Math.Cos(ang), c.Y + r * Math.Sin(ang));
                if ((next - prev).Length > tol * 1e-3) segs.Add(new ProfileSeg(prev, next, Math.Tan(sweep / n / 4)));
                prev = next;
            }
            return;
        }
        if (piece.IsLinear(tol * 1e-3))
        {
            var a = L(piece.PointAtStart);
            var b = L(piece.PointAtEnd);
            if ((b - a).Length > tol * 1e-3) segs.Add(new ProfileSeg(a, b, 0));
            return;
        }
        foreach (var part in Fit(piece, tol)) AddPiece(part, frame, tol, segs);
    }

    static double Deviation(Curve c, List<ProfileSeg> segs, Plane frame)
    {
        var loop = ProfileGeometry.LoopCurve(segs, frame);
        return MaxDistance(c, [loop]);
    }

    public static Brep? CreateBrep(Plane frame, double halfHeight, ExtrudeProfile profile, double tol)
    {
        var bottom = new Plane(frame.Origin - frame.ZAxis * halfHeight, frame.XAxis, frame.YAxis);
        var loops = profile.Loops.Select(l => (Curve)ProfileGeometry.LoopCurve(l, bottom)).ToArray();
        var caps = Brep.CreatePlanarBreps(loops, tol);
        if (caps == null || caps.Length == 0) return null;
        var path = new LineCurve(bottom.Origin, frame.Origin + frame.ZAxis * halfHeight);
        var result = new Brep();
        foreach (var cap in caps)
            foreach (var face in cap.Faces)
            {
                var solid = face.CreateExtrusion(path, true);
                if (solid == null) return null;
                if (solid.SolidOrientation == BrepSolidOrientation.Inward) solid.Flip();
                result.Append(solid);
            }
        return result.IsValid ? result : null;
    }
}
