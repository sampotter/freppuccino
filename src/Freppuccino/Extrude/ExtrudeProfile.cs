using System.Security.Cryptography;
using Freppuccino.Meshing;
using Rhino.Geometry;

namespace Freppuccino.Extrude;

public readonly record struct ProfileSeg(Point2d A, Point2d B, double Bulge)
{
    public bool IsLine => Bulge == 0;
}

public sealed class ExtrudeProfile
{
    public const int FormatVersion = 1;

    public IReadOnlyList<IReadOnlyList<ProfileSeg>> Loops { get; }
    public string Hash { get; }

    public ExtrudeProfile(IReadOnlyList<IReadOnlyList<ProfileSeg>> loops)
    {
        Loops = loops;
        Hash = Convert.ToHexString(SHA256.HashData(ToBytes())).Substring(0, 16);
    }

    public int SegmentCount => Loops.Sum(l => l.Count);

    static readonly Dictionary<string, ProfileField> fields = [];
    static readonly Queue<string> order = new();
    ProfileField? cached;

    public ProfileField Field
    {
        get
        {
            if (cached != null) return cached;
            lock (fields)
            {
                if (fields.TryGetValue(Hash, out var f)) return cached = f;
                f = new ProfileField(Loops.Select(l => (IReadOnlyList<ProfileArc>)l.Select(s => new ProfileArc(s.A.X, s.A.Y, s.B.X, s.B.Y, s.Bulge)).ToList()).ToList());
                fields[Hash] = f;
                order.Enqueue(Hash);
                while (order.Count > 64) fields.Remove(order.Dequeue());
                return cached = f;
            }
        }
    }

    public BoundingBox Bounds2d()
    {
        var b = BoundingBox.Empty;
        foreach (var loop in Loops)
            foreach (var s in loop)
            {
                b.Union(new Point3d(s.A.X, s.A.Y, 0));
                b.Union(new Point3d(s.B.X, s.B.Y, 0));
                if (s.Bulge == 0) continue;
                var arc = ProfileGeometry.Arc(s);
                foreach (var dir in new[] { new Vector2d(1, 0), new Vector2d(-1, 0), new Vector2d(0, 1), new Vector2d(0, -1) })
                    if (ProfileGeometry.ArcContainsDirection(s, arc, dir))
                        b.Union(new Point3d(arc.Center.X + dir.X * arc.Radius, arc.Center.Y + dir.Y * arc.Radius, 0));
            }
        return b;
    }

    public byte[] ToBytes()
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            w.Write(FormatVersion);
            w.Write(Loops.Count);
            foreach (var loop in Loops)
            {
                w.Write(loop.Count);
                foreach (var s in loop)
                {
                    w.Write(s.A.X); w.Write(s.A.Y);
                    w.Write(s.B.X); w.Write(s.B.Y);
                    w.Write(s.Bulge);
                }
            }
        }
        return ms.ToArray();
    }

    public static ExtrudeProfile? FromBytes(byte[]? bytes)
    {
        if (bytes == null || bytes.Length < 8) return null;
        try
        {
            using var r = new BinaryReader(new MemoryStream(bytes));
            if (r.ReadInt32() != FormatVersion) return null;
            int n = r.ReadInt32();
            if (n <= 0 || n > 1_000_000) return null;
            var loops = new List<IReadOnlyList<ProfileSeg>>(n);
            for (int i = 0; i < n; i++)
            {
                int m = r.ReadInt32();
                if (m <= 0 || m > 10_000_000) return null;
                var loop = new List<ProfileSeg>(m);
                for (int j = 0; j < m; j++)
                    loop.Add(new ProfileSeg(new Point2d(r.ReadDouble(), r.ReadDouble()), new Point2d(r.ReadDouble(), r.ReadDouble()), r.ReadDouble()));
                loops.Add(loop);
            }
            return new ExtrudeProfile(loops);
        }
        catch (EndOfStreamException) { return null; }
    }
}

public readonly record struct ArcInfo(Point2d Center, double Radius, double Sweep);

public static class ProfileGeometry
{
    public static ArcInfo Arc(ProfileSeg s)
    {
        var chord = s.B - s.A;
        double c = chord.Length, sweep = 4 * Math.Atan(s.Bulge);
        double r = c / (2 * Math.Abs(Math.Sin(sweep / 2)));
        var mid = new Point2d((s.A.X + s.B.X) / 2, (s.A.Y + s.B.Y) / 2);
        var left = new Vector2d(-chord.Y / c, chord.X / c);
        double sagToCenter = r * Math.Cos(sweep / 2);
        var center = mid + left * (Math.Sign(s.Bulge) * sagToCenter);
        return new ArcInfo(center, r, sweep);
    }

    public static bool ArcContainsDirection(ProfileSeg s, ArcInfo a, Vector2d dir)
    {
        double a0 = Math.Atan2(s.A.Y - a.Center.Y, s.A.X - a.Center.X);
        double t = Math.Atan2(dir.Y, dir.X) - a0;
        if (a.Sweep > 0)
        {
            t = Wrap(t);
            return t <= a.Sweep;
        }
        t = Wrap(-t);
        return t <= -a.Sweep;
    }

    static double Wrap(double t)
    {
        t %= 2 * Math.PI;
        return t < 0 ? t + 2 * Math.PI : t;
    }

    public static Point2d MidPoint(ProfileSeg s)
    {
        if (s.Bulge == 0) return new Point2d((s.A.X + s.B.X) / 2, (s.A.Y + s.B.Y) / 2);
        var chord = s.B - s.A;
        double c = chord.Length;
        var right = new Vector2d(chord.Y / c, -chord.X / c);
        double sag = s.Bulge * c / 2;
        return new Point2d((s.A.X + s.B.X) / 2 + right.X * sag, (s.A.Y + s.B.Y) / 2 + right.Y * sag);
    }

    public static Curve ToCurve(ProfileSeg s, Plane frame)
    {
        var a = frame.PointAt(s.A.X, s.A.Y);
        var b = frame.PointAt(s.B.X, s.B.Y);
        if (s.Bulge == 0) return new LineCurve(a, b);
        var m = MidPoint(s);
        return new ArcCurve(new Arc(a, frame.PointAt(m.X, m.Y), b));
    }

    public static PolyCurve LoopCurve(IReadOnlyList<ProfileSeg> loop, Plane frame)
    {
        var pc = new PolyCurve();
        foreach (var s in loop) pc.AppendSegment(ToCurve(s, frame));
        return pc;
    }
}
