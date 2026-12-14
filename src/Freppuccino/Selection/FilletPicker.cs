using System.Drawing;
using Freppuccino.Commands;
using Freppuccino.Csg;
using Freppuccino.Scene;
using Freppuccino.Ui;
using Rhino;
using Rhino.Display;
using Rhino.Geometry;
using Rhino.Input.Custom;
using Rhino.UI;
using Point = System.Drawing.Point;

namespace Freppuccino.Selection;

internal sealed class FilletPicker(FilletSession session) : MouseCallback
{
    static readonly Color Gold = Color.FromArgb(255, 163, 43);
    static readonly Color Teal = Color.FromArgb(0, 166, 191);
    FilletGuide? hover;
    RhinoView? drag;
    Point start, end;
    bool radius, center;
    double initial, scale;
    Point3d origin;
    (Guid, int)? last;
    long lastClick;

    public void Start()
    {
        Enabled = true;
        DisplayPipeline.DrawForeground += Draw;
    }

    public void Stop()
    {
        Enabled = false;
        DisplayPipeline.DrawForeground -= Draw;
    }

    static Point2d Handle(RhinoViewport vp, Point3d point, double r)
    {
        var p = vp.WorldToClient(point);
        vp.GetWorldToScreenScale(point, out double pixels);
        return new(p.X + 28 + r * pixels, p.Y - 28);
    }

    (Transform Frame, Point3d Mid)? Anchor => session.Joining ? session.JoinGuide :
        session.Anchor is { } g ? (g.Frame, g.Mid) : null;

    protected override void OnMouseDown(MouseCallbackEventArgs e)
    {
        if (e.MouseButton != MouseButton.Left || e.View?.Document != session.Document || !FrepPicker.IsFrepView(e.View.ActiveViewport)) return;
        e.Cancel = true;
        drag = e.View;
        start = end = e.ViewportPoint;
        var vp = drag.ActiveViewport;
        var mouse = new Point2d(start.X, start.Y);
        radius = center = false;
        if (Anchor is not { } a) return;
        initial = session.Radius;
        radius = Handle(vp, a.Mid, initial).DistanceTo(mouse) < 16;
        origin = session.Center ?? a.Mid;
        center = !radius && session.Region > 0 && vp.WorldToClient(origin).DistanceTo(mouse) < 10;
        vp.GetWorldToScreenScale(center ? origin : a.Mid, out scale);
    }

    protected override void OnMouseMove(MouseCallbackEventArgs e)
    {
        if (e.View?.Document != session.Document || !FrepPicker.IsFrepView(e.View.ActiveViewport)) return;
        end = e.ViewportPoint;
        var vp = e.View.ActiveViewport;
        if (drag != null)
        {
            if (scale > 0 && (radius || center))
            {
                if (radius) session.Radius = Math.Max(0, initial + (end.X - start.X) / scale);
                else session.Center = origin + (vp.CameraX * (end.X - start.X) - vp.CameraY * (end.Y - start.Y)) / scale;
                session.Update();
            }
            else drag.Redraw();
            return;
        }
        if (session.Joining) return;
        var candidate = Hit(vp, end);
        if (candidate == hover) return;
        hover = candidate;
        e.View.Redraw();
    }

    protected override void OnMouseUp(MouseCallbackEventArgs e)
    {
        if (drag == null || e.MouseButton != MouseButton.Left) return;
        e.Cancel = true;
        var vp = drag.ActiveViewport;
        drag = null;
        end = e.ViewportPoint;
        if (!radius && !center && !session.Joining)
        {
            bool band = IsBand();
            var hit = band ? null : Hit(vp, end);
            long now = Environment.TickCount64;
            bool twice = hit != null && last == hit.Key && now - lastClick < 450;
            lastClick = now;
            last = hit?.Key;
            if (!e.CtrlKeyDown && !e.ShiftKeyDown && !twice) session.Chosen.Clear();
            if (hit != null) session.Last = hit;
            IEnumerable<FilletGuide> targets = band ? session.Guides.Where(g => InBand(vp, g))
                : hit == null ? [] : twice || session.Chain ? Chain(hit) : [hit];
            foreach (var g in targets)
            {
                if (e.CtrlKeyDown) session.Chosen.Remove(g.Key);
                else session.Chosen.Add(g.Key);
            }
            session.Update();
        }
        GetBaseClass.PostCustomMessage(session);
    }

    IEnumerable<FilletGuide> Chain(FilletGuide seed)
    {
        var found = new HashSet<FilletGuide> { seed };
        var queue = new Queue<FilletGuide>();
        queue.Enqueue(seed);
        double tol = session.Document.ModelAbsoluteTolerance;
        while (queue.TryDequeue(out var a))
        {
            yield return a;
            foreach (var b in session.Guides)
            {
                if (b.Join != null || seed.Join != null) continue;
                if (b.Id != seed.Id || found.Contains(b)) continue;
                if (!Touch(a.Points, b.Points, tol)) continue;
                found.Add(b);
                queue.Enqueue(b);
            }
        }
    }

    static bool Touch(Point3d[] a, Point3d[] b, double tol)
    {
        foreach (int i in new[] { 0, a.Length - 1 })
            foreach (int j in new[] { 0, b.Length - 1 })
                if (a[i].DistanceTo(b[j]) <= tol && (a[i == 0 ? 1 : i-1] - a[i]).IsParallelTo(b[j == 0 ? 1 : j-1] - b[j], 0.105) == -1) return true;
        return false;
    }

    bool IsBand() => Math.Abs(start.X - end.X) > 4 || Math.Abs(start.Y - end.Y) > 4;

    bool InBand(RhinoViewport vp, FilletGuide g)
    {
        var rect = Rectangle.FromLTRB(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Max(start.X, end.X), Math.Max(start.Y, end.Y));
        var points = g.Points.Select(p => vp.WorldToClient(p)).ToArray();
        bool Inside(Point2d p) => p.X >= rect.Left && p.X <= rect.Right && p.Y >= rect.Top && p.Y <= rect.Bottom;
        if (end.X >= start.X) return points.All(Inside);
        if (points.Any(Inside)) return true;
        for (int i = 1; i < points.Length; i++)
        {
            var a = points[i-1];
            var dir = points[i] - a;
            double lo = 0, hi = 1;
            bool Clip(double x, double dx, double min, double max)
            {
                if (dx == 0) return x >= min && x <= max;
                double u = (min - x) / dx, v = (max - x) / dx;
                lo = Math.Max(lo, Math.Min(u, v));
                hi = Math.Min(hi, Math.Max(u, v));
                return lo <= hi;
            }
            if (Clip(a.X, dir.X, rect.Left, rect.Right) && Clip(a.Y, dir.Y, rect.Top, rect.Bottom)) return true;
        }
        return false;
    }

    FilletGuide? Hit(RhinoViewport vp, Point at)
    {
        var p = new Point2d(at.X, at.Y);
        double best = 10, depth = double.MaxValue;
        FilletGuide? result = null;
        foreach (var g in session.Guides)
        {
            var a = vp.WorldToClient(g.Points[0]);
            for (int i = 1; i < g.Points.Length; i++)
            {
                var b = vp.WorldToClient(g.Points[i]);
                var v = b - a;
                double t = Math.Clamp((p - a) * v / Math.Max(v.SquareLength, 1e-12), 0, 1);
                double d = p.DistanceTo(a + t * v);
                a = b;
                if (d > best + 0.01) continue;
                double z = (g.Points[i-1] + t * (g.Points[i] - g.Points[i-1]) - vp.CameraLocation) * vp.CameraDirection;
                if (z <= 0 || (d >= best - 0.01 && z >= depth)) continue;
                result = g;
                best = d;
                depth = z;
            }
        }
        return result;
    }

    void Draw(object? sender, DrawEventArgs e)
    {
        if (e.RhinoDoc != session.Document || !FrepPicker.IsFrepView(e.Viewport)) return;
        var dp = e.Display;
        var vp = e.Viewport;
        foreach (var guide in session.Guides)
        {
            if (session.Joining) break;
            bool chosen = session.Chosen.Contains(guide.Key);
            bool hot = hover == guide;
            dp.DrawPolyline(guide.Points, hot ? Teal : chosen ? Gold : guide.Join != null ? Color.MediumPurple : Color.FromArgb(84, 99, 110), hot || chosen ? 3 : 1);
        }
        if (drag?.ActiveViewport.Id == vp.Id && !radius && !center && IsBand())
        {
            PointF a = start, b = end, c = new(a.X, b.Y), d = new(b.X, a.Y);
            var ink = end.X < start.X ? Teal : Gold;
            dp.Draw2dLine(a, c, ink, 1);
            dp.Draw2dLine(a, d, ink, 1);
            dp.Draw2dLine(b, c, ink, 1);
            dp.Draw2dLine(b, d, ink, 1);
        }
        if (Anchor is not { } g) return;
        var pos = vp.WorldToClient(g.Mid);
        var knob = Handle(vp, g.Mid, session.Radius);
        dp.Draw2dLine(new PointF((float)pos.X, (float)pos.Y), new PointF((float)knob.X, (float)knob.Y), Gold, 2);
        dp.DrawDot((int)knob.X, (int)knob.Y, $"R {session.Radius:0.###}", Gold, Color.Black);
        if (session.Region == 0 || !g.Frame.TryGetInverse(out var inv)) return;
        var at = session.Center ?? g.Mid;
        Region(dp, g.Frame, inv * at, session.Region, session.EffectiveSize);
        dp.DrawDot(at, "+", Teal, Color.White);
    }

    static void Region(DisplayPipeline dp, Transform frame, Point3d center, int shape, double size)
    {
        var bounds = new Interval(-size, size);
        if (shape == 2)
        {
            var box = new Box(new Plane(center, Vector3d.ZAxis), bounds, bounds, bounds);
            foreach (var l in box.BoundingBox.GetEdges()) dp.DrawLine(frame * l.From, frame * l.To, Teal, 1);
            return;
        }
        foreach (var normal in new[] { Vector3d.XAxis, Vector3d.YAxis, Vector3d.ZAxis })
        {
            var circle = new Circle(new Plane(center, normal), size);
            dp.DrawPolyline(Enumerable.Range(0, 65).Select(i => frame * circle.PointAt(i * Math.PI / 32)), Teal, 1);
        }
    }

    public static void DrawSelected(RhinoDoc doc, DisplayPipeline dp)
    {
        var selected = UiController.SelectedNodes(doc);
        if (selected.Count == 0 || FilletSession.Active != null) return;
        var scene = FrepScene.Get(doc);
        foreach (var id in selected)
        {
            if (scene.Tree.Find(id) is not { Op: FrepOp.Fillet } node || node.Param(0) != 0) continue;
            foreach (var inst in FrepInstances.Compute(scene.Tree, scene.Ids).Instances.Where(i => i.Path.Contains(id)))
            {
                var p = scene.Primitives[scene.Ids.ToList().IndexOf(inst.Object)];
                var frame = inst.T * FilletEdge.LocalFrame(p);
                if (node.Param(FilletPlan.Header) == FilletPlan.Join)
                {
                    var parent = Transform.Identity;
                    foreach (var ancestor in inst.Path.TakeWhile(x => x != id)) parent *= scene.Tree.Find(ancestor)!.M;
                    if (node.Param(1) != 0)
                        Region(dp, parent, new(node.Param(2), node.Param(3), node.Param(4)), (int)node.Param(1), node.Param(5));
                    break;
                }
                var edges = FilletEdge.For(p);
                foreach (int i in FilletPlan.Edges(node))
                    if ((uint)i < edges.Length && edges[i].Points.Length > 1)
                        dp.DrawPolyline(edges[i].Points.Select(v => frame * v), Gold, 2);
                if (node.Param(1) != 0)
                    Region(dp, frame, new(node.Param(2), node.Param(3), node.Param(4)), (int)node.Param(1), node.Param(5));
            }
        }
    }
}
