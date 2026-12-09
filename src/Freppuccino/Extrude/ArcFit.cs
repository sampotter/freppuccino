namespace Freppuccino.Extrude;

public readonly record struct FitSeg(double Ax, double Ay, double Bx, double By, double Bulge, bool SmoothStart);

public sealed class ArcFitBudgetException(string message) : Exception(message);

public readonly struct Iv
{
    public readonly double Lo, Hi;

    public Iv(double lo, double hi) { Lo = lo; Hi = hi; }

    public static Iv Of(double x) => new(x, x);

    public double Mid => 0.5 * (Lo + Hi);

    public bool Finite => double.IsFinite(Lo) && double.IsFinite(Hi);

    static double Dn(double x) => Math.BitDecrement(x);

    static double Up(double x) => Math.BitIncrement(x);

    public static Iv operator +(Iv a, Iv b) => new(Dn(a.Lo + b.Lo), Up(a.Hi + b.Hi));

    public static Iv operator -(Iv a, Iv b) => new(Dn(a.Lo - b.Hi), Up(a.Hi - b.Lo));

    public static Iv operator -(Iv a) => new(-a.Hi, -a.Lo);

    public static Iv operator *(Iv a, Iv b)
    {
        double p = a.Lo * b.Lo, q = a.Lo * b.Hi, r = a.Hi * b.Lo, s = a.Hi * b.Hi;
        if (double.IsNaN(p) || double.IsNaN(q) || double.IsNaN(r) || double.IsNaN(s)) return new(double.NaN, double.NaN);
        return new(Dn(Math.Min(Math.Min(p, q), Math.Min(r, s))), Up(Math.Max(Math.Max(p, q), Math.Max(r, s))));
    }

    public static Iv operator /(Iv a, Iv b)
    {
        if (!(b.Lo > 0 || b.Hi < 0)) return new(double.NaN, double.NaN);
        double p = a.Lo / b.Lo, q = a.Lo / b.Hi, r = a.Hi / b.Lo, s = a.Hi / b.Hi;
        return new(Dn(Math.Min(Math.Min(p, q), Math.Min(r, s))), Up(Math.Max(Math.Max(p, q), Math.Max(r, s))));
    }

    public Iv Sqr() => this * this;

    public Iv Abs() => Lo >= 0 ? this : Hi <= 0 ? -this : new(0, Math.Max(-Lo, Hi));

    public Iv Sqrt() => Lo < 0 ? new(double.NaN, double.NaN) : new(Lo == 0 ? 0 : Dn(Math.Sqrt(Lo)), Up(Math.Sqrt(Hi)));

    public static Iv Max(Iv a, Iv b) => new(Math.Max(a.Lo, b.Lo), Math.Max(a.Hi, b.Hi));
}

public readonly record struct HPoint(Iv X, Iv Y, Iv W)
{
    public double Ex => X.Mid / W.Mid;
    public double Ey => Y.Mid / W.Mid;
}

public sealed class ArcFitStats
{
    public int Certificates;
    public int Fallbacks;
    public int MaxCertificates = 4_000_000;
    public int MaxSegments = 200_000;
}

public static class ArcFit
{
    public const int MaxDepth = 24;
    public const double MaxBulge = 0.41421356237309503;
    const double LegFloor = 1e-9;
    const int PairSteps = 52;
    const double TwoPow53 = 9007199254740992.0;

    public static HPoint Project(double x, double y, double z, double w, double ox, double oy, double oz, double xx, double xy, double xz, double yx, double yy, double yz)
    {
        Iv W = Iv.Of(w), rx = Iv.Of(x) - Iv.Of(ox) * W, ry = Iv.Of(y) - Iv.Of(oy) * W, rz = Iv.Of(z) - Iv.Of(oz) * W;
        return new HPoint(rx * Iv.Of(xx) + ry * Iv.Of(xy) + rz * Iv.Of(xz), rx * Iv.Of(yx) + ry * Iv.Of(yy) + rz * Iv.Of(yz), W);
    }

    public static (HPoint[] Left, HPoint[] Right) Split(HPoint[] p, double s)
    {
        int n = p.Length;
        var t = (HPoint[])p.Clone();
        var l = new HPoint[n];
        var r = new HPoint[n];
        Iv a = Iv.Of(1 - s), b = Iv.Of(s);
        for (int k = 0; k < n; k++)
        {
            l[k] = t[0];
            r[n - 1 - k] = t[n - 1 - k];
            for (int i = 0; i < n - 1 - k; i++)
                t[i] = new HPoint(t[i].X * a + t[i + 1].X * b, t[i].Y * a + t[i + 1].Y * b, t[i].W * a + t[i + 1].W * b);
        }
        return (l, r);
    }

    static (double X, double Y) Eval(HPoint[] p, double s)
    {
        int n = p.Length;
        var x = new double[n];
        var y = new double[n];
        var w = new double[n];
        for (int i = 0; i < n; i++) { x[i] = p[i].X.Mid; y[i] = p[i].Y.Mid; w[i] = p[i].W.Mid; }
        for (int k = 1; k < n; k++)
            for (int i = 0; i < n - k; i++)
            {
                x[i] = x[i] * (1 - s) + x[i + 1] * s;
                y[i] = y[i] * (1 - s) + y[i + 1] * s;
                w[i] = w[i] * (1 - s) + w[i + 1] * s;
            }
        return (x[0] / w[0], y[0] / w[0]);
    }

    static double Binom(int n, int k)
    {
        double r = 1;
        for (int i = 1; i <= k; i++) r = r * (n - k + i) / i;
        return Math.Round(r);
    }

    static Iv[] Product(Iv[] f, Iv[] g)
    {
        int n = f.Length - 1;
        var h = new Iv[2 * n + 1];
        for (int k = 0; k <= 2 * n; k++)
        {
            Iv sum = Iv.Of(0);
            for (int i = Math.Max(0, k - n); i <= Math.Min(n, k); i++)
                sum = sum + Iv.Of(Binom(n, i) * Binom(n, k - i)) * f[i] * g[k - i];
            h[k] = sum / Iv.Of(Binom(2 * n, k));
        }
        return h;
    }

    static double PowerOfTwoAbove(double x)
    {
        int e = Math.ILogB(x);
        return Math.ScaleB(1.0, e + 1);
    }

    public static double Certify(HPoint[] piece, FitSeg seg, double delta)
    {
        Iv ax = Iv.Of(seg.Ax), ay = Iv.Of(seg.Ay), bx = Iv.Of(seg.Bx), by = Iv.Of(seg.By), b = Iv.Of(seg.Bulge);
        Iv dx = bx - ax, dy = by - ay;
        Iv l2 = dx.Sqr() + dy.Sqr();
        if (!(l2.Lo > 0)) return double.NaN;
        if (Math.Abs(seg.Bulge) > MaxBulge) return double.NaN;
        Iv one = Iv.Of(1), two = Iv.Of(2), half = Iv.Of(0.5);
        Iv sweepCheck = b.Sqr() + two * b.Abs() - one;
        if (!(sweepCheck.Hi <= 0)) return double.NaN;
        Iv mx = (ax + bx) * half + b * dy * half, my = (ay + by) * half - b * dx * half;
        Iv onePlus = one + b.Sqr();
        Iv k = two * b / onePlus;
        Iv cosH = (one - b.Sqr()) / onePlus;
        Iv sinH = two * b / onePlus;
        double sigma = seg.Bulge < 0 ? -1 : 1;
        Iv sg = Iv.Of(sigma);

        int n = piece.Length;
        double wmax = 0;
        foreach (var p in piece) wmax = Math.Max(wmax, p.W.Hi);
        if (!(wmax > 0) || !double.IsFinite(wmax)) return double.NaN;
        Iv ws = Iv.Of(PowerOfTwoAbove(wmax));
        var X = new Iv[n];
        var Y = new Iv[n];
        var W = new Iv[n];
        for (int i = 0; i < n; i++)
        {
            if (!(piece[i].W.Lo > 0)) return double.NaN;
            Iv w = piece[i].W / ws;
            Iv rx = (piece[i].X - mx * piece[i].W) / ws, ry = (piece[i].Y - my * piece[i].W) / ws;
            X[i] = two * (rx * dx + ry * dy) / l2;
            Y[i] = two * (ry * dx - rx * dy) / l2;
            W[i] = w;
        }

        Iv dn = Iv.Of(delta);
        Iv q = k.Abs() * dn;
        if (!(q.Hi <= 0.5)) return double.NaN;

        var xx = Product(X, X);
        var yy = Product(Y, Y);
        var yw = Product(Y, W);
        var ww = Product(W, W);
        Iv upperK = dn * (two + q), lowerK = dn * (two - q);
        for (int i = 0; i <= 2 * (n - 1); i++)
        {
            Iv st = sg * (k * (xx[i] + yy[i]) - two * yw[i]);
            Iv hu = st - upperK * ww[i];
            Iv hl = st + lowerK * ww[i];
            if (!hu.Finite || !hl.Finite) return double.NaN;
            if (!(hu.Hi <= 0) || !(hl.Lo >= 0)) return double.NaN;
        }

        for (int i = 0; i < n; i++)
        {
            Iv branch = W[i] * half - k * Y[i];
            if (!branch.Finite || !(branch.Lo >= 0)) return double.NaN;
        }

        Iv eta = Iv.Of(0);
        Iv sA = -sinH;
        for (int i = 0; i < n; i++)
        {
            Iv gA = ((X[i] + W[i]) * cosH + (Y[i] - b * W[i]) * sA) / W[i];
            Iv gB = ((W[i] - X[i]) * cosH + (b * W[i] - Y[i]) * sinH) / W[i];
            if (!gA.Finite || !gB.Finite) return double.NaN;
            eta = Iv.Max(eta, Iv.Max(-gA, -gB));
            if (i == 0) eta = Iv.Max(eta, gA.Abs());
            if (i == n - 1) eta = Iv.Max(eta, gB.Abs());
        }

        Iv bound = (dn + two * eta / (one - q)) * l2.Sqrt() * half;
        return bound.Finite ? bound.Hi : double.NaN;
    }

    static (double X, double Y) Unit(double x, double y)
    {
        double l = Math.Sqrt(x * x + y * y);
        return (x / l, y / l);
    }

    static (double X, double Y) Euclid(HPoint p) => (p.Ex, p.Ey);

    static double PolygonLength(HPoint[] p)
    {
        double s = 0;
        for (int i = 0; i + 1 < p.Length; i++)
        {
            var a = Euclid(p[i]);
            var c = Euclid(p[i + 1]);
            s += Math.Sqrt((c.X - a.X) * (c.X - a.X) + (c.Y - a.Y) * (c.Y - a.Y));
        }
        return s;
    }

    static bool StartTangent(HPoint[] p, out (double X, double Y) t)
    {
        var a = Euclid(p[0]);
        var c = Euclid(p[1]);
        double len = Math.Sqrt((c.X - a.X) * (c.X - a.X) + (c.Y - a.Y) * (c.Y - a.Y));
        t = default;
        if (!(len > LegFloor * PolygonLength(p)) || !double.IsFinite(len)) return false;
        t = ((c.X - a.X) / len, (c.Y - a.Y) / len);
        return true;
    }

    static bool EndTangent(HPoint[] p, out (double X, double Y) t)
    {
        var a = Euclid(p[^2]);
        var c = Euclid(p[^1]);
        double len = Math.Sqrt((c.X - a.X) * (c.X - a.X) + (c.Y - a.Y) * (c.Y - a.Y));
        t = default;
        if (!(len > LegFloor * PolygonLength(p)) || !double.IsFinite(len)) return false;
        t = ((c.X - a.X) / len, (c.Y - a.Y) / len);
        return true;
    }

    static double StartBulge((double X, double Y) a, (double X, double Y) c, (double X, double Y) t)
    {
        double ex = c.X - a.X, ey = c.Y - a.Y;
        double alpha = Math.Atan2(t.X * ey - t.Y * ex, t.X * ex + t.Y * ey);
        double bulge = Math.Tan(alpha / 2);
        return Math.Abs(bulge) < 1e-9 ? 0 : bulge;
    }

    static double EndBulge((double X, double Y) a, (double X, double Y) c, (double X, double Y) t)
    {
        double ex = c.X - a.X, ey = c.Y - a.Y;
        double alpha = Math.Atan2(ex * t.Y - ey * t.X, ex * t.X + ey * t.Y);
        double bulge = Math.Tan(alpha / 2);
        return Math.Abs(bulge) < 1e-9 ? 0 : bulge;
    }

    static double? Biarc((double X, double Y) p0, (double X, double Y) p1, (double X, double Y) t0, (double X, double Y) t1)
    {
        double vx = p1.X - p0.X, vy = p1.Y - p0.Y;
        double tx = t0.X + t1.X, ty = t0.Y + t1.Y;
        double a = 2 * (1 - (t0.X * t1.X + t0.Y * t1.Y));
        double b = vx * tx + vy * ty;
        double c = vx * vx + vy * vy;
        if (!double.IsFinite(a) || !double.IsFinite(b) || !double.IsFinite(c) || !(c > 0)) return null;
        double d;
        if (a > 0)
        {
            double disc = b * b + a * c;
            if (!(disc >= 0)) return null;
            double r = Math.Sqrt(disc);
            d = b >= 0 ? c / (b + r) : (r - b) / a;
        }
        else
        {
            if (!(b > 0)) return null;
            d = c / (2 * b);
        }
        return double.IsFinite(d) && d > 0 ? d : null;
    }

    static double PairSplit(HPoint[] piece, (double X, double Y) j, (double X, double Y) tj)
    {
        double Side(double s)
        {
            var p = Eval(piece, s);
            return (p.X - j.X) * tj.X + (p.Y - j.Y) * tj.Y;
        }
        double lo = 0, hi = 1;
        double flo = Side(lo);
        for (int i = 0; i < PairSteps; i++)
        {
            double mid = 0.5 * (lo + hi);
            double fm = Side(mid);
            if ((fm < 0) == (flo < 0)) { lo = mid; flo = fm; }
            else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    static double CertifyPair(HPoint[] piece, double ts, FitSeg s1, FitSeg s2, double share, ArcFitStats stats)
    {
        var (left, right) = Split(piece, ts);
        for (double delta0 = share / 16; delta0 <= share / 2 * 1.000001; delta0 *= 2)
        {
            stats.Certificates += 2;
            if (stats.Certificates > stats.MaxCertificates) throw new ArcFitBudgetException("the fit needs too much work at this tolerance");
            double hc1 = 0.5 * Math.Sqrt((s1.Bx - s1.Ax) * (s1.Bx - s1.Ax) + (s1.By - s1.Ay) * (s1.By - s1.Ay));
            double hc2 = 0.5 * Math.Sqrt((s2.Bx - s2.Ax) * (s2.Bx - s2.Ax) + (s2.By - s2.Ay) * (s2.By - s2.Ay));
            double b1 = Certify(left, s1, delta0 / hc1);
            if (!(b1 <= share)) continue;
            double b2 = Certify(right, s2, delta0 / hc2);
            if (!(b2 <= share)) continue;
            return Math.Max(b1, b2);
        }
        return double.NaN;
    }

    public static double FitSpan(HPoint[] span, (double X, double Y) start, (double X, double Y) end, double share, double exact, List<FitSeg> output, ArcFitStats stats)
    {
        if (!StartTangent(span, out var t0) || !EndTangent(span, out var t1))
            return Chords(span, start, end, share, MaxDepth, output, stats, false);
        return Fit(span, start, end, t0, t1, share, exact, MaxDepth, false, output, stats);
    }

    public static double ChordSpan(HPoint[] span, (double X, double Y) start, (double X, double Y) end, double share, List<FitSeg> output, ArcFitStats stats) =>
        Chords(span, start, end, share, MaxDepth, output, stats, false);

    static double Fit(HPoint[] piece, (double X, double Y) p0, (double X, double Y) p1, (double X, double Y) t0, (double X, double Y) t1,
        double share, double exact, int depth, bool smoothStart, List<FitSeg> output, ArcFitStats stats)
    {
        if (output.Count > stats.MaxSegments) throw new ArcFitBudgetException("the profile needs too many segments at this tolerance");
        if (Biarc(p0, p1, t0, t1) is { } d)
        {
            var j = (X: 0.5 * (p0.X + d * t0.X + p1.X - d * t1.X), Y: 0.5 * (p0.Y + d * t0.Y + p1.Y - d * t1.Y));
            double b1 = StartBulge(p0, j, t0), b2 = EndBulge(j, p1, t1);
            double c1 = Math.Sqrt((j.X - p0.X) * (j.X - p0.X) + (j.Y - p0.Y) * (j.Y - p0.Y));
            double c2 = Math.Sqrt((p1.X - j.X) * (p1.X - j.X) + (p1.Y - j.Y) * (p1.Y - j.Y));
            if (double.IsFinite(j.X) && double.IsFinite(j.Y) && Math.Abs(b1) <= MaxBulge && Math.Abs(b2) <= MaxBulge && c1 > exact && c2 > exact)
            {
                var s1 = new FitSeg(p0.X, p0.Y, j.X, j.Y, b1, smoothStart);
                var s2 = new FitSeg(j.X, j.Y, p1.X, p1.Y, b2, true);
                var tj = ArcEndTangent(s1);
                double ts = PairSplit(piece, j, tj);
                if (ts > 0 && ts < 1)
                {
                    double bound = CertifyPair(piece, ts, s1, s2, share, stats);
                    if (double.IsFinite(bound))
                    {
                        output.Add(s1);
                        output.Add(s2);
                        return bound;
                    }
                }
            }
        }
        if (depth == 0) return Chords(piece, p0, p1, share, MaxDepth, output, stats, smoothStart);
        var (l, r) = Split(piece, 0.5);
        var ps = Euclid(l[^1]);
        if (!EndTangent(l, out var ts2) || !double.IsFinite(ps.X) || !double.IsFinite(ps.Y))
            return Chords(piece, p0, p1, share, MaxDepth, output, stats, smoothStart);
        double e1 = Fit(l, p0, ps, t0, ts2, share, exact, depth - 1, smoothStart, output, stats);
        double e2 = Fit(r, ps, p1, ts2, t1, share, exact, depth - 1, true, output, stats);
        return Math.Max(e1, e2);
    }

    static double SegmentDistance((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        double ex = b.X - a.X, ey = b.Y - a.Y;
        double len2 = ex * ex + ey * ey;
        double t = len2 > 0 ? Math.Clamp(((p.X - a.X) * ex + (p.Y - a.Y) * ey) / len2, 0, 1) : 0;
        double dx = p.X - (a.X + ex * t), dy = p.Y - (a.Y + ey * t);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    static double Chords(HPoint[] piece, (double X, double Y) p0, (double X, double Y) p1, double share, int depth, List<FitSeg> output, ArcFitStats stats, bool smoothStart)
    {
        if (depth == MaxDepth) stats.Fallbacks++;
        var first = Euclid(piece[0]);
        var last = Euclid(piece[^1]);
        double ends = Math.Max(Math.Sqrt((first.X - p0.X) * (first.X - p0.X) + (first.Y - p0.Y) * (first.Y - p0.Y)),
            Math.Sqrt((last.X - p1.X) * (last.X - p1.X) + (last.Y - p1.Y) * (last.Y - p1.Y)));
        double hull = 0;
        foreach (var p in piece) hull = Math.Max(hull, SegmentDistance(Euclid(p), p0, p1));
        double bound = hull + ends;
        if (bound <= share)
        {
            output.Add(new FitSeg(p0.X, p0.Y, p1.X, p1.Y, 0, false));
            return bound;
        }
        if (depth == 0) throw new ArcFitBudgetException("a curve could not be flattened within tolerance");
        if (output.Count > stats.MaxSegments) throw new ArcFitBudgetException("the profile needs too many segments at this tolerance");
        var (l, r) = Split(piece, 0.5);
        var ps = Euclid(l[^1]);
        return Math.Max(Chords(l, p0, ps, share, depth - 1, output, stats, false), Chords(r, ps, p1, share, depth - 1, output, stats, false));
    }

    public static (double X, double Y) ArcEndTangent(FitSeg s)
    {
        var u = Unit(s.Bx - s.Ax, s.By - s.Ay);
        double a = 2 * Math.Atan(s.Bulge);
        return (u.X * Math.Cos(a) - u.Y * Math.Sin(a), u.X * Math.Sin(a) + u.Y * Math.Cos(a));
    }

    public static (double X, double Y) ArcStartTangent(FitSeg s)
    {
        var u = Unit(s.Bx - s.Ax, s.By - s.Ay);
        double a = -2 * Math.Atan(s.Bulge);
        return (u.X * Math.Cos(a) - u.Y * Math.Sin(a), u.X * Math.Sin(a) + u.Y * Math.Cos(a));
    }

    public static double JointResidual(FitSeg prev, FitSeg next)
    {
        var a = ArcEndTangent(prev);
        var b = ArcStartTangent(next);
        return Math.Abs(Math.Atan2(a.X * b.Y - a.Y * b.X, a.X * b.X + a.Y * b.Y));
    }
}
