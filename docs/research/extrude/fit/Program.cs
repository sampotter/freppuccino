using System.Diagnostics;
using System.Text.Json;
using Freppuccino.Extrude;

var profiles = JsonSerializer.Deserialize<Dictionary<string, double[][][]>>(File.ReadAllText(args[0]))!;
var fixtures = new List<(string Name, List<List<HPoint[]>> Loops, bool Closed)>();
foreach (var (name, loops) in profiles)
{
    fixtures.Add((name, loops.Select(UniformCubic).ToList(), true));
}
fixtures.Add(("ellipse", [Ellipse(2, 1)], true));
fixtures.Add(("rational_cubic", [[H((0, 0, 1), (1, 2, 3), (3, 2, 0.5), (4, 0, 1))]], false));
fixtures.Add(("inflection", [[H((0, 0, 1), (1, 1, 1), (2, -1, 1), (3, 0, 1))]], false));
fixtures.Add(("zero_end_leg", [[H((0, 0, 1), (0, 0, 1), (1, 1, 1), (2, 0, 1))]], false));
fixtures.Add(("cusp", [[H((0, 0, 1), (1, 1, 1), (0, 1, 1), (1, 0, 1))]], false));
fixtures.Add(("degree6", [[H((0, 0, 1), (0.5, 1.2, 1), (1.4, -0.3, 2), (2, 1.5, 1), (2.6, -1, 0.7), (3.3, 0.8, 1), (4, 0, 1))]], false));
fixtures.Add(("weights_1e-3_1e3", [[H((0, 0, 1), (1, 2, 1e3), (2, -1, 1e-3), (3, 1, 50), (4, 0, 1))]], false));
fixtures.Add(("weights_1e-3_1e3_x1e6", [[HScaled(1e6, (0, 0, 1), (1, 2, 1e3), (2, -1, 1e-3), (3, 1, 50), (4, 0, 1))]], false));
fixtures.Add(("weights_1e-3_1e3_x1e-6", [[HScaled(1e-6, (0, 0, 1), (1, 2, 1e3), (2, -1, 1e-3), (3, 1, 50), (4, 0, 1))]], false));
fixtures.Add(("near_line", [[H((0, 0, 1), (1, 1e-7, 1), (2, -1e-7, 1), (3, 0, 1))]], false));
fixtures.Add(("near_flat_arc", [[H((0, 0, 1), (1, 2e-4, 1), (2, 2e-4, 1), (3, 0, 1))]], false));
fixtures.Add(("line_then_arc", [[H((0, 0, 1), (1, 0, 1), (2, 0, 1), (3, 0, 1)), H((3, 0, 1), (4, 0, Math.Sqrt(0.5)), (4, 1, 1))]], false));
fixtures.Add(("degree24", [[H(Enumerable.Range(0, 25).Select(i => ((double)i, Math.Sin(i * 0.7) * 2, 1.0 + (i % 3))).ToArray())]], false));
fixtures.Add(("corner", [[H((0, 0, 1), (1, 1, 1), (2, 1, 1), (3, 0, 1)), H((3, 0, 1), (3.2, -1, 1), (4, -1.5, 1), (5, -0.5, 1))]], false));

Console.WriteLine("fixture tolRel spans segs chordSegs ratio fallbacks bound/share maxResidual/smoothJoints sampledSrcToFit sampledFitToSrc sampled/bound certs ms");
bool allOk = true;
foreach (var (name, loops, closed) in fixtures)
{
    var spans = loops.SelectMany(l => l).ToList();
    double size = Size(spans);
    foreach (double rel in new[] { 1e-4, 1e-5, 1e-6 })
    {
        double tol = rel * size, share = 0.7 * tol, exact = tol * 1e-3;
        var stats = new ArcFitStats();
        var segs = new List<FitSeg>();
        var owner = new List<int>();
        double bound = 0;
        var sw = Stopwatch.StartNew();
        int s = -1;
        foreach (var loop in loops)
        for (int li = 0; li < loop.Count; li++)
        {
            s++;
            var sp = loop[li];
            var start = li > 0 ? (segs[^1].Bx, segs[^1].By) : (sp[0].Ex, sp[0].Ey);
            var end = closed && li == loop.Count - 1 ? (segs.Count > 0 && li > 0 ? FirstOf(segs, owner, s - li) : (sp[^1].Ex, sp[^1].Ey)) : (sp[^1].Ex, sp[^1].Ey);
            int before = segs.Count;
            bool smooth = li > 0 && ArcFit.SmoothJoin(loop[li - 1], sp);
            bound = Math.Max(bound, ArcFit.FitSpan(sp, start, end, share, exact, segs, stats, smooth));
            if (closed && li == loop.Count - 1 && ArcFit.SmoothJoin(sp, loop[0]))
            {
                int f = owner.IndexOf(s - li);
                segs[f] = segs[f] with { SmoothStart = true };
            }
            for (int i = before; i < segs.Count; i++) owner.Add(s);
        }
        sw.Stop();
        int chordCount = spans.Sum(sp => Flatten(sp, share, 24));
        double residual = 0;
        int joints = 0;
        for (int i = 0; i < segs.Count; i++)
        {
            if (!segs[i].SmoothStart) continue;
            int prev = i - 1;
            if (prev < 0 || owner[prev] < LoopStart(loops, owner[i])) prev = LoopEnd(owner, loops, owner[i]);
            residual = Math.Max(residual, ArcFit.JointResidual(segs[prev], segs[i]));
            joints++;
        }
        double fwd = 0, back = 0;
        for (s = 0; s < spans.Count; s++)
        {
            var mine = Enumerable.Range(0, segs.Count).Where(i => owner[i] == s).Select(i => segs[i]).ToList();
            for (int i = 0; i <= 2000; i++)
            {
                var p = Point(spans[s], i / 2000.0);
                fwd = Math.Max(fwd, mine.Min(g => SegDist(p, g)));
            }
            foreach (var g in mine)
                for (int i = 0; i <= 200; i++)
                    back = Math.Max(back, CurveDist(spans[s], SegPoint(g, i / 200.0)));
        }
        double sampled = Math.Max(fwd, back);
        bool ok = sampled <= bound && bound <= share;
        allOk &= ok;
        Console.WriteLine($"{name} {rel:0e0} {spans.Count} {segs.Count} {chordCount} {(double)segs.Count / chordCount:0.000} {stats.Fallbacks} {bound / share:0.000} {residual:0.0e0}/{joints} {fwd / share:0.000e0} {back / share:0.000e0} {sampled / bound:0.000} {stats.Certificates} {sw.Elapsed.TotalMilliseconds:0} {(ok ? "OK" : "VIOLATION")}");
    }
}
Console.WriteLine(allOk ? "ALL OK" : "VIOLATIONS");

static int Flatten(HPoint[] p, double eps, int depth)
{
    var a = (p[0].Ex, p[0].Ey); var b = (p[^1].Ex, p[^1].Ey);
    double d = 0;
    foreach (var q in p) d = Math.Max(d, LineDist((q.Ex, q.Ey), a, b));
    if (d <= eps || depth == 0) return 1;
    var (l, r) = ArcFit.Split(p, 0.5);
    return Flatten(l, eps, depth - 1) + Flatten(r, eps, depth - 1);
}

static double LineDist((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
{
    double ex = b.X - a.X, ey = b.Y - a.Y, l2 = ex * ex + ey * ey;
    double t = l2 > 0 ? Math.Clamp(((p.X - a.X) * ex + (p.Y - a.Y) * ey) / l2, 0, 1) : 0;
    return Math.Sqrt(Math.Pow(p.X - a.X - ex * t, 2) + Math.Pow(p.Y - a.Y - ey * t, 2));
}

static int LoopStart(List<List<HPoint[]>> loops, int span)
{
    int s = 0;
    foreach (var l in loops) { if (span < s + l.Count) return s; s += l.Count; }
    return s;
}

static int LoopEnd(List<int> owner, List<List<HPoint[]>> loops, int span)
{
    int s = 0;
    foreach (var l in loops) { if (span < s + l.Count) return owner.LastIndexOf(s + l.Count - 1); s += l.Count; }
    return owner.Count - 1;
}

static HPoint[] HScaled(double k, params (double X, double Y, double W)[] p) =>
    p.Select(q => new HPoint(Iv.Of(q.X * q.W * k), Iv.Of(q.Y * q.W * k), Iv.Of(q.W * k))).ToArray();

static (double, double) FirstOf(List<FitSeg> segs, List<int> owner, int span)
{
    int i = owner.IndexOf(span);
    return (segs[i].Ax, segs[i].Ay);
}

static HPoint[] H(params (double X, double Y, double W)[] p) =>
    p.Select(q => new HPoint(Iv.Of(q.X * q.W), Iv.Of(q.Y * q.W), Iv.Of(q.W))).ToArray();

static List<HPoint[]> UniformCubic(double[][] pts)
{
    int n = pts.Length;
    var spans = new List<HPoint[]>();
    for (int i = 0; i < n; i++)
    {
        var a = pts[i]; var b = pts[(i + 1) % n]; var c = pts[(i + 2) % n]; var d = pts[(i + 3) % n];
        spans.Add(H(((a[0] + 4 * b[0] + c[0]) / 6, (a[1] + 4 * b[1] + c[1]) / 6, 1), ((2 * b[0] + c[0]) / 3, (2 * b[1] + c[1]) / 3, 1),
            ((b[0] + 2 * c[0]) / 3, (b[1] + 2 * c[1]) / 3, 1), ((b[0] + 4 * c[0] + d[0]) / 6, (b[1] + 4 * c[1] + d[1]) / 6, 1)));
    }
    return spans;
}

static List<HPoint[]> Ellipse(double a, double b)
{
    double w = Math.Sqrt(0.5);
    return [H((a, 0, 1), (a, b, w), (0, b, 1)), H((0, b, 1), (-a, b, w), (-a, 0, 1)), H((-a, 0, 1), (-a, -b, w), (0, -b, 1)), H((0, -b, 1), (a, -b, w), (a, 0, 1))];
}

static double Size(List<HPoint[]> spans)
{
    double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
    foreach (var s in spans)
        for (int i = 0; i <= 200; i++)
        {
            var p = Point(s, i / 200.0);
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X); minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
        }
    return Math.Max(maxX - minX, maxY - minY);
}

static (double X, double Y) Point(HPoint[] p, double t)
{
    int n = p.Length;
    var x = p.Select(q => q.X.Mid).ToArray();
    var y = p.Select(q => q.Y.Mid).ToArray();
    var w = p.Select(q => q.W.Mid).ToArray();
    for (int k = 1; k < n; k++)
        for (int i = 0; i < n - k; i++)
        {
            x[i] = x[i] * (1 - t) + x[i + 1] * t;
            y[i] = y[i] * (1 - t) + y[i + 1] * t;
            w[i] = w[i] * (1 - t) + w[i + 1] * t;
        }
    return (x[0] / w[0], y[0] / w[0]);
}

static double CurveDist(HPoint[] p, (double X, double Y) q)
{
    const int N = 4000;
    double best = double.MaxValue; int bi = 0;
    for (int i = 0; i <= N; i++)
    {
        var c = Point(p, (double)i / N);
        double d = (c.X - q.X) * (c.X - q.X) + (c.Y - q.Y) * (c.Y - q.Y);
        if (d < best) { best = d; bi = i; }
    }
    double lo = Math.Max(0, (bi - 1.0) / N), hi = Math.Min(1, (bi + 1.0) / N);
    for (int it = 0; it < 80; it++)
    {
        double m1 = lo + (hi - lo) / 3, m2 = hi - (hi - lo) / 3;
        var c1 = Point(p, m1); var c2 = Point(p, m2);
        double d1 = (c1.X - q.X) * (c1.X - q.X) + (c1.Y - q.Y) * (c1.Y - q.Y);
        double d2 = (c2.X - q.X) * (c2.X - q.X) + (c2.Y - q.Y) * (c2.Y - q.Y);
        if (d1 < d2) hi = m2; else lo = m1;
        best = Math.Min(best, Math.Min(d1, d2));
    }
    return Math.Sqrt(best);
}

static (double X, double Y, double R, double A0, double Sweep) ArcOf(FitSeg g)
{
    double dx = g.Bx - g.Ax, dy = g.By - g.Ay, c = Math.Sqrt(dx * dx + dy * dy);
    double sweep = 4 * Math.Atan(g.Bulge);
    double r = c / (2 * Math.Sin(Math.Abs(sweep) / 2));
    double mx = (g.Ax + g.Bx) / 2, my = (g.Ay + g.By) / 2;
    double h = r * Math.Cos(sweep / 2) * Math.Sign(sweep);
    double cx = mx - dy / c * h, cy = my + dx / c * h;
    return (cx, cy, r, Math.Atan2(g.Ay - cy, g.Ax - cx), sweep);
}

static (double X, double Y) SegPoint(FitSeg g, double t)
{
    if (g.Bulge == 0) return (g.Ax + (g.Bx - g.Ax) * t, g.Ay + (g.By - g.Ay) * t);
    var a = ArcOf(g);
    double ang = a.A0 + a.Sweep * t;
    return (a.X + a.R * Math.Cos(ang), a.Y + a.R * Math.Sin(ang));
}

static double SegDist((double X, double Y) p, FitSeg g)
{
    if (g.Bulge == 0)
    {
        double ex = g.Bx - g.Ax, ey = g.By - g.Ay, l2 = ex * ex + ey * ey;
        double t = Math.Clamp(((p.X - g.Ax) * ex + (p.Y - g.Ay) * ey) / l2, 0, 1);
        return Math.Sqrt(Math.Pow(p.X - g.Ax - ex * t, 2) + Math.Pow(p.Y - g.Ay - ey * t, 2));
    }
    var a = ArcOf(g);
    double ang = Math.Atan2(p.Y - a.Y, p.X - a.X) - a.A0;
    double rel = a.Sweep > 0 ? Mod(ang) : Mod(-ang);
    double best = Math.Min(Dist(p, (g.Ax, g.Ay)), Dist(p, (g.Bx, g.By)));
    if (rel <= Math.Abs(a.Sweep)) best = Math.Min(best, Math.Abs(Math.Sqrt(Math.Pow(p.X - a.X, 2) + Math.Pow(p.Y - a.Y, 2)) - a.R));
    return best;
}

static double Mod(double a) { a %= 2 * Math.PI; return a < 0 ? a + 2 * Math.PI : a; }

static double Dist((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
