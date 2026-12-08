namespace Freppuccino.Meshing;

public readonly record struct ProfileArc(double Ax, double Ay, double Bx, double By, double Bulge);

public sealed class ProfileField
{
    public const int TexWidth = 1024;
    public const int MaxTexels = 1 << 22;
    const double FlagTurn = Math.PI / 3;

    readonly struct Seg
    {
        public readonly double Mx, My, Tx, Ty, K, Hc, Ye;
        public readonly int FlagStart, FlagEnd;

        public Seg(double mx, double my, double tx, double ty, double k, double hc, double ye, int fs, int fe)
        {
            Mx = mx; My = my; Tx = tx; Ty = ty; K = k; Hc = hc; Ye = ye; FlagStart = fs; FlagEnd = fe;
        }
    }

    readonly Seg[] segs;
    int[] cellStart = [], cellCount = [], lists = [];
    int listBudget;

    sealed class OverBudget : Exception;

    public int SegmentCount => segs.Length;
    public double MinX { get; }
    public double MinY { get; }
    public double MaxX { get; }
    public double MaxY { get; }
    public double GridX { get; }
    public double GridY { get; }
    public double Cell { get; }
    public int Nx { get; }
    public int Ny { get; }
    public int MaxList { get; }

    public ProfileField(IReadOnlyList<IReadOnlyList<ProfileArc>> loops, double pad = 0.25)
    {
        var list = new List<Seg>();
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var loop in loops)
        {
            int n = loop.Count;
            if (n == 0) continue;
            var flags = new int[n];
            for (int i = 0; i < n; i++)
            {
                var (_, t1) = Tangents(loop[i]);
                var (t0, _) = Tangents(loop[(i + 1) % n]);
                double turn = Math.Atan2(t1.X * t0.Y - t1.Y * t0.X, t1.X * t0.X + t1.Y * t0.Y);
                flags[i] = Math.Abs(turn) > FlagTurn ? (turn > 0 ? 1 : -1) : 0;
            }
            for (int i = 0; i < n; i++)
            {
                var s = Encode(loop[i], flags[(i + n - 1) % n], flags[i]);
                list.Add(s);
                Extend(loop[i], ref minX, ref minY, ref maxX, ref maxY);
            }
        }
        segs = [.. list];
        if (segs.Length == 0) throw new ArgumentException("empty profile", nameof(loops));
        MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY;

        double size = Math.Max(maxX - minX, maxY - minY);
        if (!(size > 0) || !double.IsFinite(size)) throw new ArgumentException("degenerate profile", nameof(loops));
        double p = pad * size;
        double w = maxX - minX + 2 * p, h = maxY - minY + 2 * p;
        var all = Enumerable.Range(0, segs.Length).ToArray();
        for (int res = Math.Clamp((int)Math.Round(8 * Math.Sqrt(segs.Length)), 32, 128); ; res /= 2)
        {
            Cell = Math.Max(w, h) / res;
            Nx = Math.Max(1, (int)Math.Ceiling(w / Cell));
            Ny = Math.Max(1, (int)Math.Ceiling(h / Cell));
            GridX = minX - p - (Nx * Cell - w) / 2;
            GridY = minY - p - (Ny * Cell - h) / 2;
            listBudget = 4 * (MaxTexels - 2 * segs.Length - Nx * Ny);
            if (listBudget < segs.Length) throw new ArgumentException("profile exceeds the scene texture budget", nameof(loops));
            cellStart = new int[Nx * Ny];
            cellCount = new int[Nx * Ny];
            var flat = new List<int>();
            try
            {
                Build(0, 0, Pow2(Math.Max(Nx, Ny)), all, flat);
            }
            catch (OverBudget) when (res > 1)
            {
                continue;
            }
            lists = [.. flat];
            break;
        }
        MaxList = cellCount.Max();
    }

    static int Pow2(int n)
    {
        int p = 1;
        while (p < n) p <<= 1;
        return p;
    }

    void Build(int ix, int iy, int span, int[] parent, List<int> flat)
    {
        if (ix >= Nx || iy >= Ny) return;
        if (span == 1)
        {
            var survivors = new HashSet<int>();
            const int sub = 4;
            double sc = Cell / sub;
            for (int sy = 0; sy < sub; sy++)
                for (int sx = 0; sx < sub; sx++)
                    foreach (var i in Candidates(GridX + ix * Cell + (sx + 0.5) * sc, GridY + iy * Cell + (sy + 0.5) * sc, sc * Math.Sqrt(0.5), parent))
                        survivors.Add(i);
            int c = iy * Nx + ix;
            cellStart[c] = flat.Count;
            cellCount[c] = survivors.Count;
            flat.AddRange(survivors.OrderBy(i => i));
            if (flat.Count > listBudget) throw new OverBudget();
            return;
        }
        double size = span * Cell;
        var mine = Candidates(GridX + ix * Cell + size / 2, GridY + iy * Cell + size / 2, size * Math.Sqrt(0.5), parent);
        int half = span / 2;
        Build(ix, iy, half, mine, flat);
        Build(ix + half, iy, half, mine, flat);
        Build(ix, iy + half, half, mine, flat);
        Build(ix + half, iy + half, half, mine, flat);
    }

    int[] Candidates(double cx, double cy, double rho, int[] parent)
    {
        var d = new double[parent.Length];
        double best = double.MaxValue;
        for (int j = 0; j < parent.Length; j++)
        {
            d[j] = Math.Sqrt(SegDist2(segs[parent[j]], cx, cy, out _));
            if (d[j] < best) best = d[j];
        }
        double limit = best + 2 * rho;
        limit += 1e-9 * (Math.Abs(limit) + Cell);
        var r = new List<int>();
        for (int j = 0; j < parent.Length; j++)
            if (d[j] <= limit) r.Add(parent[j]);
        return [.. r];
    }

    static (Vec Start, Vec End) Tangents(ProfileArc a)
    {
        double cx = a.Bx - a.Ax, cy = a.By - a.Ay, c = Math.Sqrt(cx * cx + cy * cy);
        if (c == 0) return (new Vec(1, 0), new Vec(1, 0));
        double tx = cx / c, ty = cy / c;
        double half = 2 * Math.Atan(a.Bulge);
        double cs = Math.Cos(half), sn = Math.Sin(half);
        return (new Vec(tx * cs + ty * sn, -tx * sn + ty * cs), new Vec(tx * cs - ty * sn, tx * sn + ty * cs));
    }

    readonly record struct Vec(double X, double Y);

    static Seg Encode(ProfileArc a, int fs, int fe)
    {
        double cx = a.Bx - a.Ax, cy = a.By - a.Ay, c = Math.Sqrt(cx * cx + cy * cy);
        double ux = cx / c, uy = cy / c;
        double hc = c / 2;
        double mx = (a.Ax + a.Bx) / 2, my = (a.Ay + a.By) / 2;
        if (a.Bulge == 0) return new Seg(mx, my, ux, uy, 0, hc, 0, fs, fe);
        double H = 2 * Math.Atan(Math.Abs(a.Bulge));
        double k = Math.Sign(a.Bulge) * Math.Sin(H) / hc;
        double sag = a.Bulge * hc;
        mx += uy * sag;
        my -= ux * sag;
        double sh = Math.Sin(H / 2);
        double ye = 2 * sh * sh / k;
        return new Seg(mx, my, ux, uy, k, hc, ye, fs, fe);
    }

    static void Extend(ProfileArc a, ref double minX, ref double minY, ref double maxX, ref double maxY)
    {
        void Add(double x, double y, ref double x0, ref double y0, ref double x1, ref double y1)
        {
            x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
        }
        Add(a.Ax, a.Ay, ref minX, ref minY, ref maxX, ref maxY);
        Add(a.Bx, a.By, ref minX, ref minY, ref maxX, ref maxY);
        if (a.Bulge == 0) return;
        double cx = a.Bx - a.Ax, cy = a.By - a.Ay, c = Math.Sqrt(cx * cx + cy * cy);
        double sweep = 4 * Math.Atan(a.Bulge);
        double r = c / (2 * Math.Abs(Math.Sin(sweep / 2)));
        double off = Math.Sign(a.Bulge) * r * Math.Cos(sweep / 2);
        double ox = (a.Ax + a.Bx) / 2 - cy / c * off, oy = (a.Ay + a.By) / 2 + cx / c * off;
        double a0 = Math.Atan2(a.Ay - oy, a.Ax - ox);
        for (int q = 0; q < 4; q++)
        {
            double ang = q * Math.PI / 2;
            double t = sweep > 0 ? ang - a0 : a0 - ang;
            t %= 2 * Math.PI;
            if (t < 0) t += 2 * Math.PI;
            if (t <= Math.Abs(sweep)) Add(ox + r * Math.Cos(ang), oy + r * Math.Sin(ang), ref minX, ref minY, ref maxX, ref maxY);
        }
    }

    static double SegDist2(in Seg s, double px, double py, out double sign)
    {
        double ux = px - s.Mx, uy = py - s.My;
        double x = ux * s.Tx + uy * s.Ty, y = s.Tx * uy - s.Ty * ux;
        double k = s.K, hc = s.Hc, ye = s.Ye;
        double cosH = 1 - k * ye;
        double ax = Math.Abs(x);
        if (cosH * ax > hc * (1 - k * y))
        {
            double vx = ax - hc, vy = y - ye;
            int f = x > 0 ? s.FlagEnd : s.FlagStart;
            sign = f != 0 ? f : (cosH * vy - k * hc * vx > 0 ? -1 : 1);
            return vx * vx + vy * vy;
        }
        double r2 = x * x + y * y;
        double sd = (k * r2 - 2 * y) / (1 + Math.Sqrt(Math.Max(0, 1 - 2 * k * y + k * k * r2)));
        sign = sd < 0 ? -1 : 1;
        return sd * sd;
    }

    public double Distance(double px, double py)
    {
        double pos = double.MaxValue, neg = double.MaxValue;
        int ix = (int)Math.Floor((px - GridX) / Cell), iy = (int)Math.Floor((py - GridY) / Cell);
        if (ix >= 0 && iy >= 0 && ix < Nx && iy < Ny)
        {
            int c = iy * Nx + ix, start = cellStart[c], end = start + cellCount[c];
            for (int j = start; j < end; j++)
            {
                double d2 = SegDist2(segs[lists[j]], px, py, out var s);
                if (s > 0) pos = Math.Min(pos, d2); else neg = Math.Min(neg, d2);
            }
        }
        else
        {
            for (int j = 0; j < segs.Length; j++)
            {
                double d2 = SegDist2(segs[j], px, py, out var s);
                if (s > 0) pos = Math.Min(pos, d2); else neg = Math.Min(neg, d2);
            }
        }
        double best = Math.Min(pos, neg);
        double sign = pos < neg ? 1 : -1;
        if (Math.Abs(pos - neg) <= TieRelative * best + TieAbsolute * Cell * Cell) sign = Inside(px, py) ? -1 : 1;
        return sign * Math.Sqrt(best);
    }

    const double TieRelative = 1e-9, TieAbsolute = 1e-20;

    public bool Inside(double px, double py)
    {
        bool inside = false;
        foreach (var s in segs)
        {
            double nx = -s.Ty, ny = s.Tx;
            double ax = s.Mx - s.Tx * s.Hc + nx * s.Ye, ay = s.My - s.Ty * s.Hc + ny * s.Ye;
            double bx = s.Mx + s.Tx * s.Hc + nx * s.Ye, by = s.My + s.Ty * s.Hc + ny * s.Ye;
            if ((ay > py) != (by > py) && px < ax + (py - ay) * (bx - ax) / (by - ay)) inside = !inside;
            if (s.K == 0) continue;
            double ux = px - s.Mx, uy = py - s.My;
            double x = ux * s.Tx + uy * s.Ty, y = s.Tx * uy - s.Ty * ux;
            double r2 = x * x + y * y;
            double sd = (s.K * r2 - 2 * y) / (1 + Math.Sqrt(Math.Max(0, 1 - 2 * s.K * y + s.K * s.K * r2)));
            if (s.K * sd < 0 && s.K * (s.Ye - y) > 0) inside = !inside;
        }
        return inside;
    }

    public int TexelCount => 2 * segs.Length + Nx * Ny + (lists.Length + 3) / 4;

    public int SegmentTexel => 0;
    public int CellTexel => 2 * segs.Length;
    public int ListTexel => CellTexel + Nx * Ny;

    public void WriteTexels(float[] dst, int baseTexel)
    {
        int o = baseTexel * 4;
        foreach (var s in segs)
        {
            dst[o++] = (float)s.Mx; dst[o++] = (float)s.My; dst[o++] = (float)s.Tx; dst[o++] = (float)s.Ty;
            dst[o++] = (float)s.K; dst[o++] = (float)s.Hc; dst[o++] = (float)s.Ye; dst[o++] = (s.FlagStart + 1) + 3 * (s.FlagEnd + 1);
        }
        for (int c = 0; c < cellStart.Length; c++)
        {
            dst[o++] = cellStart[c]; dst[o++] = cellCount[c]; dst[o++] = 0; dst[o++] = 0;
        }
        for (int j = 0; j < lists.Length; j++) dst[o + j] = lists[j];
    }
}
