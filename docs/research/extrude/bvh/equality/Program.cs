using System.Reflection;
using System.Text.Json;
using Freppuccino.Meshing;

var fx = JsonSerializer.Deserialize<Dictionary<string, double[][][]>>(File.ReadAllText(args.Length > 0 ? args[0] : "fixtures.json"))!;
var BF = BindingFlags.NonPublic | BindingFlags.Instance;
var tf = typeof(ProfileField);
long totalBad = 0, totalGpuBad = 0;
foreach (var (name, loopsRaw) in fx)
{
    var loops = loopsRaw.Select(l => (IReadOnlyList<ProfileArc>)l.Select(s => new ProfileArc(s[0], s[1], s[2], s[3], s[4])).ToList()).ToList();
    var f = new ProfileField(loops);
    var flat = new ProfileField(loops);
    tf.GetField("cpuTree", BF)!.SetValue(flat, false);
    bool cpuTree = (bool)tf.GetField("cpuTree", BF)!.GetValue(f)!, gpuTree = (bool)tf.GetField("gpuTree", BF)!.GetValue(f)!;
    double size = Math.Max(f.MaxX - f.MinX, f.MaxY - f.MinY);
    double cx = (f.MinX + f.MaxX) / 2, cy = (f.MinY + f.MaxY) / 2;
    var rnd = new Random(1234);
    var pts = new List<(double, double)>();
    double gx0 = f.GridX, gy0 = f.GridY, gx1 = f.GridX + f.Nx * f.Cell, gy1 = f.GridY + f.Ny * f.Cell;
    for (int i = 0; i < 20000; i++) pts.Add((gx0 + rnd.NextDouble() * (gx1 - gx0), gy0 + rnd.NextDouble() * (gy1 - gy0)));
    for (int i = 0; i < 60000; i++)
    {
        double r = size * Math.Pow(100, rnd.NextDouble()) * 0.3, a = rnd.NextDouble() * 2 * Math.PI;
        pts.Add((cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
    }
    for (int i = 0; i < 10000; i++)
    {
        double t = rnd.NextDouble();
        int side = rnd.Next(4);
        double off = (rnd.Next(3) - 1) * Math.ScaleB(Math.Abs(gx0) + Math.Abs(gx1) + size, -52) * rnd.Next(4);
        pts.Add(side switch
        {
            0 => (gx0 + off, gy0 + t * (gy1 - gy0)),
            1 => (gx1 + off, gy0 + t * (gy1 - gy0)),
            2 => (gx0 + t * (gx1 - gx0), gy0 + off),
            _ => (gx0 + t * (gx1 - gx0), gy1 + off),
        });
    }
    var nodes = (Array)tf.GetField("cpuNodes", BF)!.GetValue(f)!;
    var gnodes = (Array)tf.GetField("gpuNodes", BF)!.GetValue(f)!;
    for (int i = 0; i < 10000 && nodes.Length > 0; i++)
    {
        var b = nodes.GetValue(rnd.Next(nodes.Length))!;
        var bt = b.GetType();
        double X0 = (double)bt.GetProperty("X0")!.GetValue(b)!, Y0 = (double)bt.GetProperty("Y0")!.GetValue(b)!, X1 = (double)bt.GetProperty("X1")!.GetValue(b)!, Y1 = (double)bt.GetProperty("Y1")!.GetValue(b)!;
        double t = rnd.NextDouble();
        pts.Add(rnd.Next(4) switch { 0 => (X0, Y0 + t * (Y1 - Y0)), 1 => (X1, Y0 + t * (Y1 - Y0)), 2 => (X0 + t * (X1 - X0), Y0), _ => (X0 + t * (X1 - X0), Y1) });
    }
    for (int i = 0; i < 5000; i++) pts.Add((cx, cy + (rnd.NextDouble() - 0.5) * 200 * size));
    for (int i = 0; i < 5000; i++) pts.Add((cx + (rnd.NextDouble() - 0.5) * 200 * size, cy));
    int bad = 0, outside = 0;
    foreach (var (px, py) in pts)
    {
        int ix = (int)Math.Floor((px - f.GridX) / f.Cell), iy = (int)Math.Floor((py - f.GridY) / f.Cell);
        if (!(ix >= 0 && iy >= 0 && ix < f.Nx && iy < f.Ny)) outside++;
        double a = f.Distance(px, py), b = flat.Distance(px, py);
        if (BitConverter.DoubleToInt64Bits(a) != BitConverter.DoubleToInt64Bits(b)) bad++;
    }
    var gpu = Gpu.Check(f, pts, size);
    totalBad += bad; totalGpuBad += gpu.Bad;
    Console.WriteLine($"{name,-24} pts {pts.Count} outsideFrac {(double)outside / pts.Count:F3} segs {f.SegmentCount,5} nodes {f.NodeCount,5} cpuTree {cpuTree,-5} gpuTree {gpuTree,-5} outside {outside} cpuDiff {bad} | gpu outside {gpu.Far} diff {gpu.Bad} evals/far full {gpu.FullEvals:F1} tree {gpu.TreeEvals:F1} visits {gpu.Visits:F1}");
}
Console.WriteLine($"TOTAL cpuDiff {totalBad} gpuDiff {totalGpuBad}");

static class Gpu
{
    static float[] tex = [];
    static (float, float, float, float) T(int i) => (tex[4 * i], tex[4 * i + 1], tex[4 * i + 2], tex[4 * i + 3]);
    static int evals;
    static void Seg(float px, float py, int t, ref float pos, ref float neg)
    {
        evals++;
        var (ax, ay, az, aw) = T(t);
        var (bx, by, bz, bw) = T(t + 1);
        float wx = px - ax, wy = py - ay;
        float x = wx * az + wy * aw, y = az * wy - aw * wx;
        float k = bx, hc = by, ye = bz;
        float cosH = 1f - k * ye;
        float axx = MathF.Abs(x);
        float d2, sg;
        if (cosH * axx > hc * (1f - k * y))
        {
            float vx = axx - hc, vy = y - ye;
            d2 = vx * vx + vy * vy;
            float fe = MathF.Floor(bw / 3f);
            float fl = x > 0f ? fe - 1f : bw - 3f * fe - 1f;
            sg = fl != 0f ? fl : (cosH * vy - k * hc * vx > 0f ? -1f : 1f);
        }
        else
        {
            float r2 = x * x + y * y;
            float sd = (k * r2 - 2f * y) / (1f + MathF.Sqrt(MathF.Max(0f, 1f - 2f * k * y + k * k * r2)));
            d2 = sd * sd;
            sg = sd < 0f ? -1f : 1f;
        }
        if (sg > 0f) pos = MathF.Min(pos, d2); else neg = MathF.Min(neg, d2);
    }
    static void Far(bool tree, float px, float py, float cxf, float cyf, float nx, float ny, int segBase, int cellBase, int nodeBase, int nodeCount, int count, float slack, ref float pos, ref float neg, ref long visits)
    {
        float ccx = Math.Clamp(cxf, 0f, nx - 1f), ccy = Math.Clamp(cyf, 0f, ny - 1f);
        int seg = tree ? (int)T(cellBase + (int)ccy * (int)nx + (int)ccx).Item3 : 0;
        int second = -1, i = 0, steps = tree ? 1 + 3 * nodeCount : count;
        for (int it = 0; it < steps; it++)
        {
            if (seg >= 0)
            {
                Seg(px, py, segBase + 2 * seg, ref pos, ref neg);
                seg = tree ? second : (seg + 1 < count ? seg + 1 : -1);
                second = -1;
                continue;
            }
            if (!tree || i >= nodeCount) break;
            visits++;
            var a = T(nodeBase + 1 + 2 * i);
            var b = T(nodeBase + 2 + 2 * i);
            float ex = MathF.Max(MathF.Max(a.Item1 - px, px - a.Item3), 0f), ey = MathF.Max(MathF.Max(a.Item2 - py, py - a.Item4), 0f);
            if (ex * ex + ey * ey > MathF.Min(pos, neg) * slack) { i = (int)b.Item1; continue; }
            if (b.Item2 > 0f)
            {
                seg = (int)b.Item3;
                second = b.Item2 > 1f ? (int)b.Item4 : -1;
                i = (int)b.Item1;
            }
            else i++;
        }
    }
    public static (int Bad, int Far, double FullEvals, double TreeEvals, double Visits) Check(ProfileField f, List<(double, double)> pts, double size)
    {
        int n = f.TexelCount(true);
        tex = new float[n * 4];
        f.WriteTexels(tex, 0, true);
        var ov = Environment.GetEnvironmentVariable("SLACK"); if (ov != null && f.NodeCount > 0) tex[4 * f.NodeTexel] = float.Parse(ov);
        float gX = (float)f.GridX, gY = (float)f.GridY, gZ = (float)f.Cell;
        int segBase = f.SegmentTexel, cellBase = f.CellTexel, nodeBase = f.NodeTexel, nodeCount = f.NodeCount;
        float nx = f.Nx, ny = f.Ny;
        int bad = 0, far = 0;
        var band = new double[4]; var bandN = new int[4];
        long fullE = 0, treeE = 0, visits = 0;
        foreach (var (dx, dy) in pts)
        {
            float px = (float)dx, py = (float)dy;
            float cxf = MathF.Floor((px - gX) / gZ), cyf = MathF.Floor((py - gY) / gZ);
            if (cxf >= 0f && cyf >= 0f && cxf < nx && cyf < ny) continue;
            if (nodeCount == 0) continue;
            var (hs, hx, hy, hr) = T(nodeBase);
            if (!(MathF.Abs(px - hx) <= hr && MathF.Abs(py - hy) <= hr)) continue;
            far++;
            float p1 = 1e30f, n1 = 1e30f, p2 = 1e30f, n2 = 1e30f;
            evals = 0;
            Far(false, px, py, cxf, cyf, nx, ny, segBase, cellBase, nodeBase, nodeCount, f.SegmentCount, hs, ref p1, ref n1, ref visits);
            fullE += evals;
            evals = 0;
            Far(true, px, py, cxf, cyf, nx, ny, segBase, cellBase, nodeBase, nodeCount, f.SegmentCount, hs, ref p2, ref n2, ref visits);
            treeE += evals;
            double dd = Math.Sqrt(MathF.Min(p1, n1)) / size; int bi = dd < 1 ? 0 : dd < 3 ? 1 : dd < 10 ? 2 : 3; band[bi] += evals; bandN[bi]++;
            float tie = (float)(1e-12 * f.Cell * f.Cell);
            float best1 = MathF.Min(p1, n1), best2 = MathF.Min(p2, n2);
            bool t1 = MathF.Abs(p1 - n1) <= 2e-5f * best1 + tie, t2 = MathF.Abs(p2 - n2) <= 2e-5f * best2 + tie;
            float s1 = t1 ? 0f : (p1 < n1 ? 1f : -1f), s2 = t2 ? 0f : (p2 < n2 ? 1f : -1f);
            if (BitConverter.SingleToInt32Bits(best1) != BitConverter.SingleToInt32Bits(best2) || s1 != s2) bad++;
        }
        Console.Write($"   bands <1S {band[0]/Math.Max(1,bandN[0]):F1} 1-3S {band[1]/Math.Max(1,bandN[1]):F1} 3-10S {band[2]/Math.Max(1,bandN[2]):F1} >10S {band[3]/Math.Max(1,bandN[3]):F1}\n");
        return (bad, far, far > 0 ? (double)fullE / far : 0, far > 0 ? (double)treeE / far : 0, far > 0 ? (double)visits / far : 0);
    }
}
