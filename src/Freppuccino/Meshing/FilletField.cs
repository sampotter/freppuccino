namespace Freppuccino.Meshing;

public sealed class FilletField(V4[] rows)
{
    public V4[] Rows { get; } = rows;

    static double Ramp(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    static double Radius(V3 q, V4 spec, V4 region)
    {
        if (region.W <= 0) return spec.X;
        var v = q - region.Xyz;
        double distance = spec.Z == 2 ? Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z))) : v.Length;
        return spec.X * Ramp((region.W - distance) / Math.Max(spec.W, 1e-9));
    }

    public double JoinRadius(V3 q)
    {
        double r = 0;
        for (int i = 0; i < Rows.Length; i += 2)
            r = Math.Max(r, Radius(q, Rows[i], Rows[i + 1]));
        return r;
    }

    public static double Round(double a, double b, double r)
    {
        double x = Math.Max(a + r, 0), y = Math.Max(b + r, 0);
        return Math.Min(Math.Max(a, b), -r) + Math.Sqrt(x * x + y * y);
    }

    public double Box(V3 q, V3 h, double d)
    {
        int x = q.X > 0 ? 1 : 0, y = q.Y > 0 ? 1 : 0, z = q.Z > 0 ? 1 : 0;
        int mx = 1 << (y + 2 * z), my = 1 << (4 + z + 2 * x), mz = 1 << (8 + x + 2 * y);
        double rx = 0, ry = 0, rz = 0;
        for (int i = 0; i < Rows.Length; i += 2)
        {
            int mask = (int)Rows[i].Y;
            double r = Radius(q, Rows[i], Rows[i + 1]);
            if ((mask & mx) != 0) rx = Math.Max(rx, Math.Min(r, Math.Min(h.Y, h.Z)));
            if ((mask & my) != 0) ry = Math.Max(ry, Math.Min(r, Math.Min(h.Z, h.X)));
            if ((mask & mz) != 0) rz = Math.Max(rz, Math.Min(r, Math.Min(h.X, h.Y)));
        }
        double a = Math.Abs(q.X) - h.X, b = Math.Abs(q.Y) - h.Y, c = Math.Abs(q.Z) - h.Z;
        d = Math.Max(d, Math.Max(Round(b, c, rx), Math.Max(Round(c, a, ry), Round(a, b, rz))));
        double corner = Math.Min(rx, Math.Min(ry, rz));
        if (corner <= 0) return d;
        var v = new V3(Math.Max(a + corner, 0), Math.Max(b + corner, 0), Math.Max(c + corner, 0));
        return Math.Max(d, v.Length + Math.Min(0, Math.Max(a, Math.Max(b, c)) + corner) - corner);
    }

    public double Rim(V3 q, double h, double bottom, double top, double d)
    {
        double sign = q.Y > 0 ? 1 : -1;
        double rim = sign > 0 ? top : bottom;
        double slope = sign * (top - bottom) / (2 * h);
        double hyp = Math.Sqrt(1 + slope * slope);
        double offset = hyp + slope;
        double r = Math.Min(CapRadius(q, sign), Math.Min(h / (1 + Math.Max(0, slope / hyp)), rim / offset));
        if (r <= 0) return d;
        double x = Math.Sqrt(q.X * q.X + q.Z * q.Z) - rim + r * offset, y = sign * q.Y - h + r;
        return x > 0 && y > -slope * x ? Math.Max(d, Math.Sqrt(x * x + y * y) - r) : d;
    }

    public double CapRadius(V3 q, double sign)
    {
        int bit = sign > 0 ? 2 : 1;
        double r = 0;
        for (int i = 0; i < Rows.Length; i += 2 + 3 * ((int)Rows[i].Y >> 2))
            if (((int)Rows[i].Y & bit) != 0) r = Math.Max(r, Radius(q, Rows[i], Rows[i + 1]));
        return r;
    }

    public double Local(V3 q, double d)
    {
        double cut = 0, fill = 0;
        for (int i = 0; i < Rows.Length;)
        {
            var spec = Rows[i];
            double r = Radius(q, spec, Rows[i + 1]);
            int stop = i + 2 + 3 * ((int)spec.Y >> 2);
            i += 2;
            if (r <= 0 || Math.Abs(d) >= 3 * r) { i = stop; continue; }
            double best = double.PositiveInfinity, delta = 0;
            for (; i < stop; i += 3)
            {
                var a = Rows[i];
                if (a.W < 0)
                {
                    var hi = Rows[i + 1];
                    double x = Math.Max(0, Math.Max(a.X - q.X, q.X - hi.X));
                    double y = Math.Max(0, Math.Max(a.Y - q.Y, q.Y - hi.Y));
                    double z = Math.Max(0, Math.Max(a.Z - q.Z, q.Z - hi.Z));
                    double limit = hi.W * r;
                    if (x*x + y*y + z*z >= Math.Min(best, limit * limit)) i += -(int)a.W - 3;
                    continue;
                }
                var axis = Rows[i + 1].Xyz;
                var bis = Rows[i + 2];
                var v = q - a.Xyz;
                double along = V3.Dot(v, axis);
                var offset = v - axis * Math.Clamp(along, 0, a.W);
                double dist = V3.Dot(offset, offset);
                if (dist >= best) continue;
                best = dist;
                delta = 0;
                double c = Math.Abs(bis.W), s = Math.Sqrt(Math.Max(0, 1 - c * c));
                double range = r / c;
                if (dist >= 4 * range * range) continue;
                double b = V3.Dot(v, bis.Xyz), t = Math.Abs(V3.Dot(v, V3.Cross(axis, bis.Xyz)));
                double u = b + range;
                if (u * s <= t * c) continue;
                double end = Math.Max(-along, along - a.W);
                double weight = Ramp(2 - Math.Sqrt(dist) / range) * Ramp(1 - end / r) * Ramp(3 - Math.Abs(d) / r);
                double arc = Math.Sqrt(u * u + t * t) - r;
                double sign = Math.Sign(bis.W);
                delta = sign * weight * Math.Max(0, arc - Math.Max(sign * d, b * c + t * s));
            }
            cut = Math.Max(cut, delta);
            fill = Math.Min(fill, delta);
        }
        return d + cut + fill;
    }
}
