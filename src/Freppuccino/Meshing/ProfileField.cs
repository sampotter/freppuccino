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

    readonly record struct Box(double X0, double Y0, double X1, double Y1)
    {
        public Box Union(Box o) => new(Math.Min(X0, o.X0), Math.Min(Y0, o.Y0), Math.Max(X1, o.X1), Math.Max(Y1, o.Y1));
        public double Dist2(double px, double py)
        {
            double ex = Math.Max(Math.Max(X0 - px, px - X1), 0), ey = Math.Max(Math.Max(Y0 - py, py - Y1), 0);
            return ex * ex + ey * ey;
        }
    }

    readonly Seg[] segs;
    int[] cellStart = [], cellCount = [], cellSeed = [], lists = [];
    int listBudget;
    int[] nodeSkip = [], nodeLeaf = [], nodeI0 = [], nodeI1 = [];
    Box[] cpuNodes = [], gpuNodes = [];
    readonly bool cpuTree, gpuTree;
    readonly double domainX, domainY, domainR, cpuSigma;
    readonly float gpuSigma;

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
    public int Sectors { get; }
    public const int Bands = 16;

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
            Sectors = segs.Length >= 12 && res >= 16 && pad >= 0.125 ? Pow2(res) : 0;
            int cells = Nx * Ny + 4 * Sectors * Bands;
            listBudget = 4 * (MaxTexels - 2 * segs.Length - cells);
            if (listBudget < segs.Length) throw new ArgumentException("profile exceeds the scene texture budget", nameof(loops));
            cellStart = new int[cells];
            cellCount = new int[cells];
            cellSeed = new int[cells];
            var flat = new List<int>();
            try
            {
                Build(0, 0, Pow2(Math.Max(Nx, Ny)), all, flat);
                if (Sectors > 0)
                    for (int side = 0; side < 4; side++)
                        BuildExterior(side, 0, Sectors, 0, Bands, all, flat);
            }
            catch (OverBudget) when (res > 1)
            {
                continue;
            }
            lists = [.. flat];
            break;
        }
        MaxList = cellCount.Max();

        domainX = (minX + maxX) / 2;
        domainY = (minY + maxY) / 2;
        domainR = 4096 * size;
        double reach = 4096 * size;
        bool profileOk = size >= Math.ScaleB(1, -32) && size <= Math.ScaleB(1, 32)
            && Math.Max(Math.Max(Math.Abs(GridX), Math.Abs(GridX + Nx * Cell)), Math.Max(Math.Abs(GridY), Math.Abs(GridY + Ny * Cell))) <= reach;
        var cpuBoxes = new Box[segs.Length];
        var gpuBoxes = new Box[segs.Length];
        bool cpuOk = profileOk, gpuOk = profileOk;
        for (int i = 0; i < segs.Length && (cpuOk || gpuOk); i++)
        {
            var s = segs[i];
            cpuOk = cpuOk && SegBox(s.Mx, s.My, s.Tx, s.Ty, s.K, s.Hc, s.Ye, size, Math.ScaleB(1, -53), Math.ScaleB(1, -30), out cpuBoxes[i]);
            if (gpuOk && SegBox((float)s.Mx, (float)s.My, (float)s.Tx, (float)s.Ty, (float)s.K, (float)s.Hc, (float)s.Ye, size, Math.ScaleB(1, -24), Math.ScaleB(1, -18), out var gb)) gpuBoxes[i] = Outward(gb);
            else gpuOk = false;
        }
        if (cpuOk || gpuOk)
        {
            var skip = new List<int>();
            var leaf = new List<int>();
            var i0 = new List<int>();
            var i1 = new List<int>();
            var cn = new List<Box>();
            var gn = new List<Box>();
            var centres = (gpuOk && !cpuOk ? gpuBoxes : cpuBoxes).Select(b => ((b.X0 + b.X1) / 2, (b.Y0 + b.Y1) / 2)).ToArray();
            void Node(int[] idx)
            {
                int me = skip.Count;
                skip.Add(0);
                var cb = cpuOk ? idx.Select(j => cpuBoxes[j]).Aggregate((a, b) => a.Union(b)) : default;
                var gb = gpuOk ? idx.Select(j => gpuBoxes[j]).Aggregate((a, b) => a.Union(b)) : default;
                cn.Add(cb);
                gn.Add(gb);
                if (idx.Length <= 2)
                {
                    leaf.Add(idx.Length);
                    i0.Add(idx[0]);
                    i1.Add(idx.Length > 1 ? idx[1] : idx[0]);
                }
                else
                {
                    leaf.Add(0);
                    i0.Add(0);
                    i1.Add(0);
                    double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
                    foreach (var j in idx)
                    {
                        x0 = Math.Min(x0, centres[j].Item1); x1 = Math.Max(x1, centres[j].Item1);
                        y0 = Math.Min(y0, centres[j].Item2); y1 = Math.Max(y1, centres[j].Item2);
                    }
                    bool alongX = x1 - x0 >= y1 - y0;
                    var sorted = idx.OrderBy(j => alongX ? centres[j].Item1 : centres[j].Item2).ThenBy(j => j).ToArray();
                    int half = sorted.Length / 2;
                    Node(sorted[..half]);
                    Node(sorted[half..]);
                }
                skip[me] = skip.Count;
            }
            Node(all);
            nodeSkip = [.. skip];
            nodeLeaf = [.. leaf];
            nodeI0 = [.. i0];
            nodeI1 = [.. i1];
            cpuNodes = [.. cn];
            gpuNodes = [.. gn];
            if (gpuOk && (long)BaseTexels + 1 + 2L * nodeSkip.Length > MaxTexels) gpuOk = false;
        }
        cpuTree = cpuOk;
        gpuTree = gpuOk;
        const double eps = 1.0 / 512, epsD = 1.0 / (1 << 22);
        double uf = Math.ScaleB(1, -24), ud = Math.ScaleB(1, -53);
        double alphaF = (float)2e-5;
        double sf = (1 + alphaF * (1 + 4 * uf) + 3e-11) * (1 + 7 * uf) / ((1 - eps) * (1 - eps));
        float sff = (float)sf;
        gpuSigma = sff < sf ? MathF.BitIncrement(sff) : sff;
        double sd = (1 + TieRelative * (1 + 4 * ud) + 3e-11) * (1 + 7 * ud) / ((1 - epsD) * (1 - epsD));
        cpuSigma = Math.BitIncrement(Math.BitIncrement(sd));
    }

    static Box Outward(Box b)
    {
        static float Down(double v) { float f = (float)v; return f > v ? MathF.BitDecrement(f) : f; }
        static float Up(double v) { float f = (float)v; return f < v ? MathF.BitIncrement(f) : f; }
        return new Box(Down(b.X0), Down(b.Y0), Up(b.X1), Up(b.Y1));
    }

    static bool SegBox(double mx, double my, double tx, double ty, double k, double hc, double ye, double size, double u, double rhoLimit, out Box box)
    {
        box = default;
        if (!(hc > 0) || !double.IsFinite(mx) || !double.IsFinite(my) || !double.IsFinite(tx) || !double.IsFinite(ty)
            || !double.IsFinite(k) || !double.IsFinite(hc) || !double.IsFinite(ye)) return false;
        double tl = Math.Sqrt(tx * tx + ty * ty);
        if (Math.Abs(tl - 1) > 4 * u || Math.Abs(k) * size > Math.ScaleB(1, 24)) return false;
        double cosH = 1 - k * ye, sinH = Math.Abs(k) * hc;
        if (cosH < 0.125) return false;
        double grad = Math.Sqrt(cosH * cosH + sinH * sinH);
        if (grad < 0.99 || grad > 1.01) return false;
        double rho = Math.Abs(k * (hc * hc + ye * ye) - 2 * ye);
        if (!(rho <= rhoLimit * hc)) return false;
        double ux = tx / tl, uy = ty / tl, nx = -uy, ny = ux;
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        void Add(double lx, double ly)
        {
            double wx = mx + lx * ux + ly * nx, wy = my + lx * uy + ly * ny;
            x0 = Math.Min(x0, wx); y0 = Math.Min(y0, wy); x1 = Math.Max(x1, wx); y1 = Math.Max(y1, wy);
        }
        Add(-hc, ye);
        Add(hc, ye);
        if (k != 0)
        {
            double ak = Math.Abs(k), sk = Math.Sign(k);
            double H = Math.Atan2(sinH, cosH);
            void Arc(double th)
            {
                double sh = Math.Sin(th / 2);
                Add(Math.Sin(th) / ak, sk * 2 * sh * sh / ak);
            }
            Arc(-H);
            Arc(H);
            foreach (var (a, b) in new[] { (ux, nx), (uy, ny) })
            {
                if (b == 0) continue;
                double th = Math.Atan(-a / (sk * b));
                if (Math.Abs(th) < H) Arc(th);
            }
        }
        double w = Math.ScaleB(Math.Abs(mx) + Math.Abs(my) + hc, -40);
        box = new Box(x0 - w, y0 - w, x1 + w, y1 + w);
        return double.IsFinite(x0) && double.IsFinite(y0) && double.IsFinite(x1) && double.IsFinite(y1);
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
            double x = GridX + ix * Cell, y = GridY + iy * Cell;
            StoreCell(iy * Nx + ix, new(x + Cell / 2, y + Cell / 2), parent, flat,
                new(x, y), new(x + Cell, y), new(x, y + Cell), new(x + Cell, y + Cell));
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

    void BuildExterior(int side, int u, int width, int v, int height, int[] parent, List<int> flat)
    {
        double cx = GridX + Nx * Cell / 2, cy = GridY + Ny * Cell / 2;
        Corner Point(double i, double j)
        {
            double a = i * (2.0 / Sectors) - 1, b = (side & 1) == 0 ? 1 : -1;
            double dx = (side < 2 ? b : a) * Nx * Cell / 2;
            double dy = (side < 2 ? a : b) * Ny * Cell / 2;
            return j == 0 ? new(dx, dy, true) : new(cx + dx * (Bands / j), cy + dy * (Bands / j));
        }
        int index = Nx * Ny + (side * Bands + v) * Sectors + u;
        bool leaf = width == 1 && height == 1;
        var mine = StoreCell(leaf ? index : -1, Point(u + width * 0.5, v + height * 0.5), parent, flat,
            Point(u, v), Point(u + width, v), Point(u, v + height), Point(u + width, v + height));
        if (leaf) return;
        int w = Math.Max(1, width / 2), h = Math.Max(1, height / 2);
        for (int j = v; j < v + height; j += h)
            for (int i = u; i < u + width; i += w)
                BuildExterior(side, i, w, j, h, mine, flat);
    }

    readonly record struct Corner(double X, double Y, bool Direction = false);

    int[] StoreCell(int cell, Corner center, int[] parent, List<int> flat, Corner a, Corner b, Corner c, Corner d)
    {
        int seed = parent[0];
        double best = double.PositiveInfinity;
        foreach (var i in parent)
        {
            double dist = SegDist2(segs[i], center.X, center.Y, out _);
            if (dist < best) { best = dist; seed = i; }
        }
        var (px, py) = ClosestPoint(segs[seed], center);
        double size = Cell * Math.Max(Nx, Ny);
        double slack = 2e-6 * size * size;
        bool Possible(in Seg t, Corner q)
        {
            if (q.Direction)
            {
                double along = q.X * t.Tx + q.Y * t.Ty, across = q.Y * t.Tx - q.X * t.Ty;
                return (t.Mx - px) * q.X + (t.My - py) * q.Y + Math.Abs(along) * t.Hc + Math.Max(0, across * t.Ye) >= -slack;
            }
            double ex = q.X - px, ey = q.Y - py;
            return SegDist2(t, q.X, q.Y, out _) <= (ex * ex + ey * ey) * 1.00003 + slack;
        }
        int start = flat.Count;
        foreach (var i in parent)
            if (i == seed || Possible(segs[i], a) || Possible(segs[i], b) || Possible(segs[i], c) || Possible(segs[i], d))
                flat.Add(i);
        if (cell < 0)
        {
            var result = new int[flat.Count - start];
            flat.CopyTo(start, result, 0, result.Length);
            flat.RemoveRange(start, flat.Count - start);
            return result;
        }
        if (flat.Count > listBudget) throw new OverBudget();
        cellStart[cell] = start;
        cellCount[cell] = flat.Count - start;
        cellSeed[cell] = seed;
        return [];
    }

    static Vec ClosestPoint(in Seg s, Corner center)
    {
        double dx = center.X - s.Mx, dy = center.Y - s.My;
        double x = dx * s.Tx + dy * s.Ty, y = s.Tx * dy - s.Ty * dx;
        double r = 1 - s.K * y;
        double wx, wy;
        if ((1 - s.K * s.Ye) * Math.Abs(x) > s.Hc * r)
        {
            wx = Math.CopySign(s.Hc, x);
            wy = s.Ye;
        }
        else
        {
            double kx = s.K * x, len = Math.Sqrt(r * r + kx * kx);
            wx = len > 0 ? x / len : 0;
            wy = len + r > 0 ? wx * kx / (len + r) : 0;
        }
        return new(s.Mx + s.Tx * wx - s.Ty * wy, s.My + s.Ty * wx + s.Tx * wy);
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

    static void Accumulate(in Seg seg, double px, double py, ref double pos, ref double neg)
    {
        double d2 = SegDist2(seg, px, py, out var s);
        if (s > 0) pos = Math.Min(pos, d2); else neg = Math.Min(neg, d2);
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
        else if (cpuTree && Math.Abs(px - domainX) <= domainR && Math.Abs(py - domainY) <= domainR)
        {
            Accumulate(segs[cellSeed[Math.Clamp(iy, 0, Ny - 1) * Nx + Math.Clamp(ix, 0, Nx - 1)]], px, py, ref pos, ref neg);
            for (int i = 0; i < nodeSkip.Length;)
            {
                if (cpuNodes[i].Dist2(px, py) > Math.Min(pos, neg) * cpuSigma) { i = nodeSkip[i]; continue; }
                if (nodeLeaf[i] > 0)
                {
                    Accumulate(segs[nodeI0[i]], px, py, ref pos, ref neg);
                    if (nodeLeaf[i] > 1) Accumulate(segs[nodeI1[i]], px, py, ref pos, ref neg);
                    i = nodeSkip[i];
                }
                else i++;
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

    int BaseTexels => 2 * segs.Length + cellStart.Length + (lists.Length + 3) / 4;
    public int NodeCount => gpuTree ? nodeSkip.Length : 0;
    public int TexelCount(bool tree) => BaseTexels + (tree && gpuTree ? 1 + 2 * nodeSkip.Length : 0);
    public int NodeTexel => BaseTexels;

    public int SegmentTexel => 0;
    public int CellTexel => 2 * segs.Length;
    public int ListTexel => CellTexel + cellStart.Length;

    public void WriteTexels(float[] dst, int baseTexel, bool tree)
    {
        int o = baseTexel * 4;
        foreach (var s in segs)
        {
            dst[o++] = (float)s.Mx; dst[o++] = (float)s.My; dst[o++] = (float)s.Tx; dst[o++] = (float)s.Ty;
            dst[o++] = (float)s.K; dst[o++] = (float)s.Hc; dst[o++] = (float)s.Ye; dst[o++] = (s.FlagStart + 1) + 3 * (s.FlagEnd + 1);
        }
        for (int c = 0; c < cellStart.Length; c++)
        {
            int start = cellStart[c], count = cellCount[c], first = lists[start];
            dst[o++] = start; dst[o++] = count; dst[o++] = cellSeed[c];
            dst[o++] = lists[start + count - 1] == first + count - 1 ? first : -1;
        }
        for (int j = 0; j < lists.Length; j++) dst[o + j] = lists[j];
        if (!tree || !gpuTree) return;
        o = (baseTexel + NodeTexel) * 4;
        dst[o++] = gpuSigma; dst[o++] = (float)domainX; dst[o++] = (float)domainY; dst[o++] = (float)domainR;
        for (int i = 0; i < nodeSkip.Length; i++)
        {
            var b = gpuNodes[i];
            dst[o++] = (float)b.X0; dst[o++] = (float)b.Y0; dst[o++] = (float)b.X1; dst[o++] = (float)b.Y1;
            dst[o++] = nodeSkip[i]; dst[o++] = nodeLeaf[i]; dst[o++] = nodeI0[i]; dst[o++] = nodeI1[i];
        }
    }
}
