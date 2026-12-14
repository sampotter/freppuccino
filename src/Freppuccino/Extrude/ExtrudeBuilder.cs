using Rhino;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;

namespace Freppuccino.Extrude;

public sealed record ExtrudeInput(Plane Frame, double HalfHeight, ExtrudeProfile Profile, double MaxDeviation, double Tolerance, IReadOnlyList<Curve> Loops,
    int FallbackPieces = 0, double JointResidual = 0, string? ChordRetry = null);

public sealed class ExtrudeBuildException(string message) : Exception(message);

public static class ExtrudeBuilder
{
    const double MaxArcSweep = 0.9 * Math.PI;
    const double PlaneShare = 0.3, JoinShare = 0.2, ChordShare = 0.7;

    public static Plane CurvesPlane(IReadOnlyList<Curve> curves, double tol) => CurvesPlane(curves, tol, out _);

    public static Plane CurvesPlane(IReadOnlyList<Curve> curves, double tol, out double deviation)
    {
        deviation = 0;
        double limit = tol * PlaneShare;
        Plane plane = Plane.Unset;
        foreach (var c in curves)
            if (c.TryGetPlane(out var p, limit)) { plane = p; break; }
        if (!plane.IsValid)
        {
            var pts = new List<Point3d>();
            foreach (var c in curves)
                foreach (var t in c.DivideByCount(32, true) ?? []) pts.Add(c.PointAt(t));
            if (Plane.FitPlaneToPoints(pts, out var fit) == PlaneFitResult.Success) plane = fit;
        }
        if (!plane.IsValid) throw new ExtrudeBuildException("the curves don't span a plane");
        foreach (var c in curves)
            foreach (var cv in Beziers(c))
            {
                double d = PlaneBound(cv, plane, limit, 12);
                if (d > limit) throw new ExtrudeBuildException($"curve at {Fmt(c.PointAtStart)} is not in the plane of the others (within {limit:G3})");
                deviation = Math.Max(deviation, d);
            }
        return plane;
    }

    const int MaxDepth = 24;

    static List<Point4d[]> Beziers(Curve c)
    {
        var nc = c.ToNurbsCurve() ?? throw new ExtrudeBuildException($"curve at {Fmt(c.PointAtStart)} has no NURBS form");
        var result = new List<Point4d[]>();
        foreach (var b in BezierCurve.CreateBeziers(nc) ?? throw new ExtrudeBuildException($"curve at {Fmt(c.PointAtStart)} can't be split into Bezier spans"))
        {
            var cv = new Point4d[b.ControlVertexCount];
            for (int i = 0; i < cv.Length; i++)
            {
                cv[i] = b.GetControlVertex4d(i);
                if (!(cv[i].W > 0) || !double.IsFinite(cv[i].X) || !double.IsFinite(cv[i].Y) || !double.IsFinite(cv[i].Z))
                    throw new ExtrudeBuildException($"curve at {Fmt(c.PointAtStart)} has a non-positive weight or invalid control point");
            }
            result.Add(cv);
        }
        return result;
    }

    static Point3d E(Point4d p) => new(p.X / p.W, p.Y / p.W, p.Z / p.W);

    static (Point4d[] Left, Point4d[] Right) Halve(Point4d[] p)
    {
        int n = p.Length;
        var t = (Point4d[])p.Clone();
        var l = new Point4d[n];
        var r = new Point4d[n];
        for (int k = 0; k < n; k++)
        {
            l[k] = t[0];
            r[n - 1 - k] = t[n - 1 - k];
            for (int i = 0; i < n - 1 - k; i++)
                t[i] = new Point4d((t[i].X + t[i + 1].X) * 0.5, (t[i].Y + t[i + 1].Y) * 0.5, (t[i].Z + t[i + 1].Z) * 0.5, (t[i].W + t[i + 1].W) * 0.5);
        }
        return (l, r);
    }

    static double PlaneBound(Point4d[] cv, Plane plane, double limit, int depth)
    {
        double max = 0;
        foreach (var p in cv) max = Math.Max(max, Math.Abs(plane.DistanceTo(E(p))));
        if (max <= limit || depth == 0) return max;
        var (l, r) = Halve(cv);
        double a = PlaneBound(l, plane, limit, depth - 1);
        return a > limit ? a : Math.Max(a, PlaneBound(r, plane, limit, depth - 1));
    }

    static double SegmentDistance(Point2d p, Point2d a, Point2d b)
    {
        var ab = b - a;
        double len2 = ab.X * ab.X + ab.Y * ab.Y;
        double t = len2 > 0 ? Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / len2, 0, 1) : 0;
        return (p - (a + ab * t)).Length;
    }

    static double Flatten(Point4d[] cv, Plane frame, double eps, int depth, List<Point2d> points)
    {
        var pts = cv.Select(p => Local(frame, E(p))).ToArray();
        double d = 0;
        foreach (var p in pts) d = Math.Max(d, SegmentDistance(p, pts[0], pts[^1]));
        if (d <= eps)
        {
            points.Add(pts[^1]);
            return d;
        }
        if (depth == 0) throw new ExtrudeBuildException($"curve near {Fmt(frame.PointAt(pts[0].X, pts[0].Y))} could not be flattened within tolerance");
        if (points.Count > ExtrudeProfile.MaxSegments) throw new ExtrudeBuildException("the profile needs too many segments at this tolerance");
        var (l, r) = Halve(cv);
        return Math.Max(Flatten(l, frame, eps, depth - 1, points), Flatten(r, frame, eps, depth - 1, points));
    }

    static Point2d Local(Plane frame, Point3d p)
    {
        frame.ClosestParameter(p, out var u, out var v);
        return new Point2d(u, v);
    }

    static string Fmt(Point3d p) => $"({p.X:0.###}, {p.Y:0.###}, {p.Z:0.###})";

    public static List<Curve> ClosedLoops(IReadOnlyList<Curve> curves, Plane plane, double tol, out double gap)
    {
        double joinTol = tol * JoinShare;
        gap = 0;
        var joined = Curve.JoinCurves(curves, joinTol, false);
        if (joined.Length < curves.Count) gap = joinTol;
        var loops = new List<Curve>();
        foreach (var c in joined)
        {
            if (!c.IsClosed)
            {
                double end = c.PointAtStart.DistanceTo(c.PointAtEnd);
                if (end <= joinTol && c.MakeClosed(joinTol)) gap = Math.Max(gap, end);
                else throw new ExtrudeBuildException($"the curves don't close: open end at {Fmt(c.PointAtStart)} and {Fmt(c.PointAtEnd)}");
            }
            var projected = Curve.ProjectToPlane(c, plane);
            if (projected == null) throw new ExtrudeBuildException($"curve at {Fmt(c.PointAtStart)} can't be projected to the profile plane");
            var extent = projected.GetBoundingBox(plane).Diagonal;
            if (Math.Min(extent.X, extent.Y) <= tol) throw new ExtrudeBuildException($"curve at {Fmt(c.PointAtStart)} encloses no area");
            loops.Add(projected);
        }
        if (loops.Count == 0) throw new ExtrudeBuildException("no closed curves");
        return loops;
    }

    public static List<(Curve Curve, bool Hole)> EvenOddRegions(List<Curve> loops, Plane plane, double tol, out double gap)
    {
        gap = 0;
        bool crossing = false;
        for (int i = 0; i < loops.Count && !crossing; i++)
        {
            var self = Intersection.CurveSelf(loops[i], tol);
            if (self != null && self.Count > 0) crossing = true;
            for (int j = i + 1; j < loops.Count && !crossing; j++)
            {
                var x = Intersection.CurveCurve(loops[i], loops[j], tol, tol);
                if (x != null && x.Count > 0) crossing = true;
            }
        }
        if (!crossing) return NestedRegions(loops, plane, tol);

        gap = tol * JoinShare;
        var regions = Curve.CreateBooleanRegions(loops, plane, false, gap);
        if (regions == null || regions.RegionCount == 0) throw new ExtrudeBuildException("the overlapping curves don't form regions");
        var result = new List<(Curve, bool)>();
        for (int r = 0; r < regions.RegionCount; r++)
        {
            var curves = regions.RegionCurves(r);
            if (curves == null || curves.Length == 0) throw new ExtrudeBuildException($"region {r} of the overlapping curves has no boundary");
            var ordered = curves.OrderByDescending(c => AreaOf(c, plane)).ToList();
            if (!InteriorPoint(ordered, loops, plane, tol, out var sample))
                throw new ExtrudeBuildException($"could not find a point inside the region bounded at {Fmt(ordered[0].PointAtStart)}; it may be thinner than the tolerance");
            int inside = loops.Count(l => l.Contains(sample, plane, tol) == PointContainment.Inside);
            if (inside % 2 == 0) continue;
            result.Add((ordered[0], false));
            foreach (var c in ordered.Skip(1)) result.Add((c, true));
        }
        if (result.Count == 0) throw new ExtrudeBuildException("the even-odd fill of the curves is empty");
        return result;
    }

    static bool InteriorPoint(List<Curve> boundary, List<Curve> loops, Plane plane, double tol, out Point3d p)
    {
        p = Point3d.Unset;
        var faces = Brep.CreatePlanarBreps(boundary, tol);
        if (faces == null || faces.Length != 1) return false;
        var mesh = Mesh.CreateFromBrep(faces[0], MeshingParameters.QualityRenderMesh);
        if (mesh == null) return false;
        double best = 0;
        foreach (var m in mesh)
            for (int f = 0; f < m.Faces.Count; f++)
            {
                var q = m.Faces.GetFaceCenter(f);
                if (boundary[0].Contains(q, plane, tol) != PointContainment.Inside) continue;
                if (boundary.Skip(1).Any(h => h.Contains(q, plane, tol) != PointContainment.Outside)) continue;
                double clearance = double.MaxValue;
                foreach (var l in loops)
                    if (l.ClosestPoint(q, out var t)) clearance = Math.Min(clearance, q.DistanceTo(l.PointAt(t)));
                if (clearance > best)
                {
                    best = clearance;
                    p = q;
                }
            }
        return best > 2 * tol;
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
        var plane = CurvesPlane(input, tol, out var planeDev);
        if (direction is { } dir && dir * plane.ZAxis < 0) plane.Flip();
        var loops = ClosedLoops(input, plane, tol, out var gap);
        var regions = EvenOddRegions(loops, plane, tol, out var regionGap);
        gap += regionGap;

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

        try
        {
            return Convert(regions, plane, frame, half, planeDev, gap, tol, new ArcFitStats());
        }
        catch (Exception ex) when (ex is ArcFitBudgetException or ExtrudeBuildException)
        {
            return Convert(regions, plane, frame, half, planeDev, gap, tol, null) with { ChordRetry = ex.Message };
        }
    }

    static ExtrudeInput Convert(List<(Curve Curve, bool Hole)> regions, Plane plane, Plane frame, double half, double planeDev, double gap, double tol, ArcFitStats? fit)
    {
        var profileLoops = new List<IReadOnlyList<ProfileSeg>>();
        var worldLoops = new List<Curve>();
        double maxDev = 0, residual = 0;
        foreach (var (curve, hole) in regions)
        {
            var c = curve.DuplicateCurve();
            var orient = c.ClosedCurveOrientation(frame);
            bool wantCcw = !hole;
            if ((orient == CurveOrientation.Clockwise && wantCcw) || (orient == CurveOrientation.CounterClockwise && !wantCcw)) c.Reverse();
            var segs = ToSegments(c, frame, tol, fit, out var dev, out var res);
            maxDev = Math.Max(maxDev, dev);
            residual = Math.Max(residual, res);
            if (fit != null && fit.Segments > ExtrudeProfile.MaxSegments) throw new ArcFitBudgetException("the profile needs too many segments at this tolerance");
            profileLoops.Add(segs);
            worldLoops.Add(ProfileGeometry.LoopCurve(segs, frame));
        }
        double bound = Math.Sqrt(planeDev * planeDev + (gap + maxDev) * (gap + maxDev));
        if (bound > tol) throw new ExtrudeBuildException($"the profile could not be converted within tolerance {tol} (bound {bound:G3}: out of plane {planeDev:G3}, joins {gap:G3}, conversion {maxDev:G3})");
        var basePlane = new Plane(plane.ClosestPoint(frame.Origin), frame.XAxis, frame.YAxis);
        CheckTopology(regions.Select(r => r.Curve).ToList(), profileLoops.Select(l => (Curve)ProfileGeometry.LoopCurve(l, basePlane)).ToList(), basePlane, tol);
        var profile = new ExtrudeProfile(profileLoops);
        return new ExtrudeInput(frame, half, profile, bound, tol, worldLoops, fit?.Fallbacks ?? 0, residual);
    }

    static void CheckTopology(List<Curve> source, List<Curve> fitted, Plane frame, double tol)
    {
        double eps = tol * 1e-3;
        for (int i = 0; i < fitted.Count; i++)
        {
            var self = Intersection.CurveSelf(fitted[i], eps);
            if (self != null && self.Count > 0)
                throw new ExtrudeBuildException($"the converted curve crosses itself near {Fmt(self[0].PointA)}; parts of it are closer than the tolerance, so lower the Tolerance");
            for (int j = 0; j < fitted.Count; j++)
            {
                if (i == j) continue;
                if (j > i)
                {
                    var fx = Intersection.CurveCurve(fitted[i], fitted[j], eps, eps);
                    if (fx != null && fx.Count > 0)
                    {
                        var sx = Intersection.CurveCurve(source[i], source[j], tol * JoinShare, tol * JoinShare);
                        if (sx == null || sx.Count < fx.Count)
                            throw new ExtrudeBuildException($"curves come closer than the tolerance near {Fmt(fx[0].PointA)}; lower the Tolerance or move them apart");
                    }
                }
                var probe = fitted[i].PointAtStart;
                var before = source[j].Contains(probe, frame, eps);
                var after = fitted[j].Contains(probe, frame, eps);
                if (before != PointContainment.Coincident && after != PointContainment.Coincident && before != after)
                    throw new ExtrudeBuildException($"converting the curves changes which one is inside which near {Fmt(probe)}; lower the Tolerance");
            }
        }
    }

    sealed class Joints
    {
        public (double X, double Y)? PrevEnd, FirstStart;
    }

    static (double X, double Y)? Dir(Plane frame, Vector3d v)
    {
        double x = v * frame.XAxis, y = v * frame.YAxis, l = Math.Sqrt(x * x + y * y);
        return l > 0 && double.IsFinite(l) ? (x / l, y / l) : null;
    }

    static void Mark(List<FitSeg> segs, int index, (double X, double Y)? start, Joints joints)
    {
        if (index == 0) joints.FirstStart = start;
        else if (index < segs.Count && !segs[index - 1].Facet && !segs[index].Facet && ArcFit.Smooth(joints.PrevEnd, start))
            segs[index] = segs[index] with { SmoothStart = true };
    }

    static List<ProfileSeg> ToSegments(Curve c, Plane frame, double tol, ArcFitStats? fit, out double deviation, out double residual)
    {
        var segs = new List<FitSeg>();
        double exact = tol * 1e-3;
        double err = 0;
        var pieces = Explode(c).ToList();
        var joints = new Joints();
        for (int i = 0; i < pieces.Count; i++) err = Math.Max(err, AddPiece(pieces[i], frame, tol, segs, fit, i == pieces.Count - 1, joints));
        if (segs.Count == 0) throw new ExtrudeBuildException($"curve at {Fmt(c.PointAtStart)} is too small");
        if (fit != null && segs.Count > 1 && !segs[^1].Facet && !segs[0].Facet && ArcFit.Smooth(joints.PrevEnd, joints.FirstStart))
            segs[0] = segs[0] with { SmoothStart = true };
        double snap = 0;
        for (int i = 0; i < segs.Count; i++)
        {
            var next = segs[(i + 1) % segs.Count];
            if (segs[i].Bx == next.Ax && segs[i].By == next.Ay) continue;
            snap = Math.Max(snap, Math.Sqrt((segs[i].Bx - next.Ax) * (segs[i].Bx - next.Ax) + (segs[i].By - next.Ay) * (segs[i].By - next.Ay)));
            segs[i] = segs[i] with { Bx = next.Ax, By = next.Ay };
            if (segs[i].Source != null && fit != null)
            {
                double b = ArcFit.Recertify(segs[i], tol * ChordShare, fit);
                if (!(b <= tol * ChordShare)) throw new ArcFitBudgetException("a fitted segment could not be certified after joining");
                err = Math.Max(err, b);
            }
        }
        residual = 0;
        if (fit != null)
            for (int i = 0; i < segs.Count; i++)
                if (segs[i].SmoothStart) residual = Math.Max(residual, ArcFit.JointResidual(segs[(i + segs.Count - 1) % segs.Count], segs[i]));
        deviation = err + snap + exact;
        return segs.Select(s => new ProfileSeg(new Point2d(s.Ax, s.Ay), new Point2d(s.Bx, s.By), s.Bulge)).ToList();
    }

    static void Add(List<FitSeg> segs, Point2d a, Point2d b, double bulge, ArcFitStats? fit)
    {
        if (fit != null && ++fit.Segments > fit.MaxSegments) throw new ArcFitBudgetException("the profile needs too many segments at this tolerance");
        segs.Add(new FitSeg(a.X, a.Y, b.X, b.Y, bulge, false));
    }

    static double AddPiece(Curve piece, Plane frame, double tol, List<FitSeg> segs, ArcFitStats? fit, bool lastPiece, Joints joints)
    {
        double exact = tol * 1e-3;
        int begin = segs.Count;
        if (piece.TryGetPolyline(out var pl) && pl.Count >= 2 && !piece.TryGetArc(frame, out _, exact))
        {
            for (int i = 0; i < pl.Count - 1; i++)
                if (pl[i].DistanceTo(pl[i + 1]) > exact) Add(segs, Local(frame, pl[i]), Local(frame, pl[i + 1]), 0, fit);
            Mark(segs, begin, Dir(frame, pl[1] - pl[0]), joints);
            joints.PrevEnd = Dir(frame, pl[pl.Count - 1] - pl[pl.Count - 2]);
            return exact;
        }
        if (piece.TryGetArc(frame, out var arc, exact) && arc.IsValid)
        {
            var arcs = new List<ProfileSeg>();
            AddArc(piece, frame, Local(frame, arc.Center), exact, arcs);
            foreach (var a in arcs) Add(segs, a.A, a.B, a.Bulge, fit);
            Mark(segs, begin, Dir(frame, piece.TangentAtStart), joints);
            joints.PrevEnd = Dir(frame, piece.TangentAtEnd);
            return exact;
        }
        if (piece.IsLinear(exact))
        {
            var a = Local(frame, piece.PointAtStart);
            var b = Local(frame, piece.PointAtEnd);
            if ((b - a).Length > exact) Add(segs, a, b, 0, fit);
            Mark(segs, begin, Dir(frame, piece.PointAtEnd - piece.PointAtStart), joints);
            joints.PrevEnd = Dir(frame, piece.PointAtEnd - piece.PointAtStart);
            return exact;
        }
        double err = 0;
        var spans = Beziers(piece);
        for (int si = 0; si < spans.Count; si++)
        {
            var cv = spans[si];
            var span = new BezierCurve(cv.Select(p => p).ToArray());
            var spanCurve = span.ToNurbsCurve();
            if (spanCurve != null && (spanCurve.IsLinear(exact) || spanCurve.TryGetArc(frame, out _, exact)))
            {
                err = Math.Max(err, AddPiece(spanCurve, frame, tol, segs, fit, false, joints));
                continue;
            }
            if (fit != null)
            {
                var h = cv.Select(p => ArcFit.Project(p.X, p.Y, p.Z, p.W, frame.OriginX, frame.OriginY, frame.OriginZ,
                    frame.XAxis.X, frame.XAxis.Y, frame.XAxis.Z, frame.YAxis.X, frame.YAxis.Y, frame.YAxis.Z)).ToArray();
                var s0 = Local(frame, E(cv[0]));
                var s1 = Local(frame, E(cv[^1]));
                (double, double) start = segs.Count > 0 ? (segs[^1].Bx, segs[^1].By) : (s0.X, s0.Y);
                (double, double) end = lastPiece && si == spans.Count - 1 && segs.Count > 0 ? (segs[0].Ax, segs[0].Ay) : (s1.X, s1.Y);
                int at = segs.Count;
                err = Math.Max(err, ArcFit.FitSpan(h, start, end, tol * ChordShare, exact, segs, fit));
                Mark(segs, at, ArcFit.SpanStart(h), joints);
                joints.PrevEnd = ArcFit.SpanEnd(h);
                continue;
            }
            int from = segs.Count;
            var pts = new List<Point2d> { Local(frame, E(cv[0])) };
            err = Math.Max(err, Flatten(cv, frame, tol * ChordShare, MaxDepth, pts));
            for (int i = 0; i < pts.Count - 1; i++)
                if ((pts[i + 1] - pts[i]).Length > exact) Add(segs, pts[i], pts[i + 1], 0, fit);
            joints.PrevEnd = null;
        }
        return err;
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
        yield return c;
    }

    static void AddArc(Curve piece, Plane frame, Point2d c, double exact, List<ProfileSeg> segs)
    {
        var a = Local(frame, piece.PointAtStart);
        var b = Local(frame, piece.PointAtEnd);
        double r = (a - c).Length;
        double sweep;
        if (piece.IsClosed)
        {
            b = a;
            sweep = piece.ClosedCurveOrientation(frame) == CurveOrientation.Clockwise ? -2 * Math.PI : 2 * Math.PI;
        }
        else
        {
            var m = Local(frame, piece.PointAt(piece.Domain.Mid));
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
            if ((next - prev).Length > exact) segs.Add(new ProfileSeg(prev, next, Math.Tan(sweep / n / 4)));
            prev = next;
        }
    }

    public static Brep? CreateBrep(Plane frame, double halfHeight, ExtrudeProfile profile, double tol)
    {
        var bottom = new Plane(frame.Origin - frame.ZAxis * halfHeight, frame.XAxis, frame.YAxis);
        var loops = profile.Loops.Select(l => (Curve)ProfileGeometry.LoopCurve(l, bottom)).ToArray();
        return CreateBrep(loops, bottom.Origin, frame.Origin + frame.ZAxis * halfHeight, tol);
    }

    internal static Brep? CreateBrep(Curve[] loops, Point3d start, Point3d end, double tol)
    {
        var caps = Brep.CreatePlanarBreps(loops, tol);
        if (caps == null || caps.Length == 0) return null;
        using var path = new LineCurve(start, end);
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
