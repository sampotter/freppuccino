using Freppuccino.Meshing;
using Freppuccino.Sdf;
using Rhino.DocObjects;
using Rhino.Geometry;
using Vector3 = System.Numerics.Vector3;

namespace Freppuccino.Scene;

public sealed class BrepSolid
{
    const string SourceKey = "Freppuccino.BrepSource";
    const string ToleranceKey = "Freppuccino.BrepTolerance";
    const string IdKey = SdfUserText.Prefix + "solid";
    static readonly Dictionary<Guid, WeakReference<BrepSolid>> cache = [];
    readonly Guid id;
    readonly Brep source;
    readonly double tolerance;
    readonly Lazy<SolidGrid> grid;
    public SolidGrid Grid => grid.Value;
    public SolidField Field { get; }
    public string Key { get; }
    public Vector3d Half { get; }

    public static BrepSolid Create(Brep input, double tolerance, out Plane frame)
    {
        if (!input.IsValid || !input.IsSolid) throw new ArgumentException("Select a valid, closed solid");
        var center = input.GetBoundingBox(true).Center;
        frame = new Plane(center, Vector3d.XAxis, Vector3d.YAxis);
        var source = input.DuplicateBrep();
        if (!source.Translate(-center.X, -center.Y, -center.Z)) throw new ArgumentException("Could not center solid");
        if (source.SolidOrientation == BrepSolidOrientation.Inward) source.Flip();
        return new BrepSolid(Guid.NewGuid(), source, tolerance);
    }

    BrepSolid(Guid id, Brep source, double tolerance)
    {
        this.id = id;
        Key = "brep-" + id.ToString("N");
        this.source = source;
        Half = source.GetBoundingBox(true).Diagonal * 0.5;
        double size = 2 * Math.Max(Half.X, Math.Max(Half.Y, Half.Z));
        if (!(size > 0 && double.IsFinite(size) && tolerance > 0)) throw new ArgumentException("Invalid size or tolerance");
        this.tolerance = Math.Clamp(tolerance, size / 40000, size / 6000);
        using var mesh = Tessellate(source, this.tolerance, size);
        var points = Array.ConvertAll(mesh.Vertices.ToPoint3fArray(), p => new Vector3(p.X, p.Y, p.Z));
        Field = new SolidField(points, mesh.Faces.ToIntArray(true));
        grid = new(() => new SolidGrid(Field, new Vector3((float)Half.X, (float)Half.Y, (float)Half.Z), (float)(size / 8000)));
        lock (cache)
        {
            if (cache.Count > 128)
                foreach (var k in cache.Where(pair => !pair.Value.TryGetTarget(out _)).Select(pair => pair.Key).ToArray()) cache.Remove(k);
            cache[id] = new(this);
        }
    }

    static Mesh Tessellate(Brep source, double tolerance, double size)
    {
        var parameters = new MeshingParameters
        {
            Tolerance = tolerance, RelativeTolerance = 0, MinimumEdgeLength = tolerance * 0.1,
            RefineGrid = true, RefineAngleInDegrees = 6, JaggedSeams = false, SimplePlanes = false, MaximumEdgeLength = size / 24
        };
        var parts = Mesh.CreateFromBrep(source, parameters);
        if (parts == null || parts.Length == 0) throw new ArgumentException("Rhino could not tessellate this solid");
        var mesh = new Mesh();
        foreach (var part in parts)
        {
            mesh.Append(part);
            part.Dispose();
        }
        mesh.Faces.ConvertQuadsToTriangles();
        mesh.Vertices.CombineIdentical(true, true);
        mesh.Faces.CullDegenerateFaces();
        mesh.Compact();
        if (!mesh.IsValid || !mesh.IsClosed || !mesh.IsManifold(true, out var oriented, out _) || !oriented)
        {
            mesh.Dispose();
            throw new ArgumentException("Rhino could not generate a closed, oriented manifold mesh");
        }
        if (mesh.SolidOrientation() < 0) mesh.Flip(true, true, true);
        return mesh;
    }

    public Brep? Proxy(Plane frame) => Placement.Mapped(source, Transform.PlaneToPlane(Plane.WorldXY, frame)) as Brep;

    public void Write(ObjectAttributes attributes)
    {
        var data = attributes.UserDictionary;
        data.Set(SourceKey, source);
        data.Set(ToleranceKey, tolerance);
        attributes.SetUserString(IdKey, id.ToString("D"));
    }

    public static BrepSolid? Read(ObjectAttributes attributes)
    {
        if (!Guid.TryParse(attributes.GetUserString(IdKey), out var id) || id == Guid.Empty) return null;
        lock (cache)
            if (cache.TryGetValue(id, out var cached) && cached.TryGetTarget(out var solid)) return solid;
        var data = attributes.UserDictionary;
        if (!data.TryGetValue(SourceKey, out var value) || value is not Brep { IsValid: true, IsSolid: true } source) return null;
        try { return new BrepSolid(id, source.DuplicateBrep(), data.GetDouble(ToleranceKey, 0)); }
        catch (ArgumentException) { return null; }
    }
}
