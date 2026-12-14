using System.Text.Json;
var fx = JsonSerializer.Deserialize<Dictionary<string, double[][][]>>(File.ReadAllText(args[0]))!;
var rnd = new Random(7);
double worst = 0; string where = "";
foreach (var (name, loops) in fx)
{
    var all = loops.SelectMany(l => l).ToArray();
    double x0 = all.Min(s => Math.Min(s[0], s[2])), x1 = all.Max(s => Math.Max(s[0], s[2])), y0 = all.Min(s => Math.Min(s[1], s[3])), y1 = all.Max(s => Math.Max(s[1], s[3]));
    double S = Math.Max(x1 - x0, y1 - y0);
    foreach (var a in all)
    {
        double cx = a[2] - a[0], cy = a[3] - a[1], c = Math.Sqrt(cx * cx + cy * cy), ux = cx / c, uy = cy / c, hc = c / 2;
        double mx = (a[0] + a[2]) / 2, my = (a[1] + a[3]) / 2, k = 0, ye = 0;
        if (a[4] != 0)
        {
            double H = 2 * Math.Atan(Math.Abs(a[4])); k = Math.Sign(a[4]) * Math.Sin(H) / hc; double sag = a[4] * hc; mx += uy * sag; my -= ux * sag; double sh = Math.Sin(H / 2); ye = 2 * sh * sh / k;
        }
        float fmx = (float)mx, fmy = (float)my, ftx = (float)ux, fty = (float)uy, fk = (float)k, fhc = (float)hc, fye = (float)ye;
        double tl = Math.Sqrt((double)ftx * ftx + (double)fty * fty), Tx = ftx / tl, Ty = fty / tl;
        double centreX = fmx - Ty / fk * (fk != 0 ? 1 : 0), centreY = fmy + Tx / fk * (fk != 0 ? 1 : 0);
        for (int i = 0; i < 400; i++)
        {
            double px, py;
            if (fk != 0 && i < 200) { double rr = Math.Abs(1 / (double)fk) * Math.Pow(10, -1 - 6 * rnd.NextDouble()), ang = rnd.NextDouble() * 2 * Math.PI; px = centreX + rr * Math.Cos(ang); py = centreY + rr * Math.Sin(ang); }
            else { double ang = rnd.NextDouble() * 2 * Math.PI, rr = S * (0.3 + 30 * rnd.NextDouble()); px = (x0 + x1) / 2 + rr * Math.Cos(ang); py = (y0 + y1) / 2 + rr * Math.Sin(ang); }
            float fpx = (float)px, fpy = (float)py;
            if (fpx > x0 - 0.24 * S && fpx < x1 + 0.24 * S && fpy > y0 - 0.24 * S && fpy < y1 + 0.24 * S) continue;
            if (Math.Abs(fpx - (x0 + x1) / 2) > 4096 * S || Math.Abs(fpy - (y0 + y1) / 2) > 4096 * S) continue;
            float wx = fpx - fmx, wy = fpy - fmy;
            float x = wx * ftx + wy * fty, y = ftx * wy - fty * wx;
            float cosH = 1f - fk * fye, ax = MathF.Abs(x), d2;
            if (cosH * ax > fhc * (1f - fk * y)) { float vx = ax - fhc, vy = y - fye; d2 = vx * vx + vy * vy; }
            else { float r2 = x * x + y * y; float sd = (fk * r2 - 2f * y) / (1f + MathF.Sqrt(MathF.Max(0f, 1f - 2f * fk * y + fk * fk * r2))); d2 = sd * sd; }
            double qx = (fpx - (double)fmx) * Tx + (fpy - (double)fmy) * Ty, qy = Tx * (fpy - (double)fmy) - Ty * (fpx - (double)fmx);
            double D;
            double dk = fk, dhc = fhc, dye = fye;
            if (dk == 0) { double ex = Math.Max(Math.Abs(qx) - dhc, 0); D = Math.Sqrt(ex * ex + qy * qy); }
            else
            {
                double r = 1 / Math.Abs(dk), ccy = 1 / dk, Hh = Math.Atan2(Math.Abs(dk) * dhc, 1 - dk * dye);
                double ang = Math.Atan2(qx, Math.Sign(dk) * (ccy - qy));
                double rho = Math.Sqrt(qx * qx + (qy - ccy) * (qy - ccy));
                if (Math.Abs(ang) <= Hh) D = Math.Abs(rho - r);
                else { double ea = Math.Sign(ang) * Hh; double exx = r * Math.Sin(ea), eyy = ccy - Math.Sign(dk) * r * Math.Cos(ea); D = Math.Sqrt((qx - exx) * (qx - exx) + (qy - eyy) * (qy - eyy)); }
            }
            double def = 1 - Math.Sqrt(d2) / D;
            if (def > worst) { worst = def; where = $"{name} k={fk} S={S} D={D:G4} i={i}"; }
        }
    }
}
Console.WriteLine($"max relative deficit {worst:E3} (GPU bound eps0 1.13e-3, eps 1.953e-3) at {where}");
