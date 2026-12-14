using System.Diagnostics;
using System.Runtime.InteropServices;
using Freppuccino.Scene;
using Freppuccino.Sdf;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace Freppuccino.Commands;

[Guid("b74964aa-ca78-4738-92df-26d75e2133a6")]
public class ToFRepCommand : Command
{
    public const string SdfType = "sdBrep";
    public const string MeshType = "sdMesh";
    uint lastDocument;
    double lastThickness;

    public override string EnglishName => "ToFRep";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
        using var go = new GetObject();
        go.SetCommandPrompt("Select Breps, surfaces or meshes to convert to F-reps in place");
        go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion | ObjectType.Mesh;
        go.SubObjectSelect = false;
        go.SetCustomGeometryFilter((o, _, _) => o is not Selection.FrepCarrier && SdfUserText.ReadType(o.Attributes) == null);
        if (go.GetMultiple(1, 0) != GetResult.Object) return go.CommandResult();
        var inputs = go.Objects().Select(r => r.Object()).ToArray();
        double thickness = 0;
        if (inputs.Any(o => IsOpen(o.Geometry)))
        {
            using var number = new GetNumber();
            number.SetCommandPrompt("Thickness for open inputs (positive along normals, negative to reverse)");
            if (lastDocument == doc.RuntimeSerialNumber && lastThickness != 0) number.SetDefaultNumber(lastThickness);
            if (number.Get() != GetResult.Number) return number.CommandResult();
            thickness = number.Number();
            if (!RhinoMath.IsValidDouble(thickness) || Math.Abs(thickness) <= RhinoMath.ZeroTolerance)
            {
                RhinoApp.WriteLine("ToFRep: enter a nonzero thickness.");
                return Result.Failure;
            }
        }
        int available = ProfileAtlas.MaxTexels - (FrepScene.Committed(doc).Atlas?.Texture.Texels.Length ?? 0) / 4;
        var solids = new List<ConvertedSolid>();
        foreach (var obj in inputs)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                var solid = Convert(doc, obj, available, thickness);
                available -= solid.Grid.Count;
                solids.Add(solid);
                if (thickness != 0)
                {
                    lastDocument = doc.RuntimeSerialNumber;
                    lastThickness = thickness;
                }
                RhinoApp.WriteLine($"ToFRep: {solid.Field.TriangleCount:N0} triangles, {solid.Grid.Count * 16 / 1048576.0:F1} MiB viewport field in {sw.Elapsed.TotalSeconds:F2} s.");
                if (solid.Grid.Depth < Meshing.SolidGrid.MaxDepth)
                    RhinoApp.WriteLine($"ToFRep: reduced viewport resolution to fit memory. Finest cell {solid.Grid.Step / (1 << solid.Grid.Depth):G4} {doc.ModelUnitSystem}.");
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine($"ToFRep: skipped {obj.Id}. {ex.Message}.");
            }
        }
        doc.Views.Redraw();
        return solids.Count > 0 ? Result.Success : Result.Failure;
    }

    static bool IsOpen(GeometryBase geometry) => geometry switch
    {
        Mesh mesh => !mesh.IsClosed,
        Brep brep => !brep.IsSolid,
        Extrusion extrusion => !extrusion.IsSolid,
        Surface surface => !surface.IsSolid,
        _ => false
    };

    static GeometryBase Thicken(GeometryBase input, double thickness, double tolerance)
    {
        if (input is Mesh mesh)
        {
            using var copy = mesh.DuplicateMesh();
            copy.Vertices.CombineIdentical(true, true);
            if (!copy.IsManifold(true, out var oriented, out _) || !oriented)
                throw new ArgumentException("Use a manifold mesh with consistent face directions");
            copy.Normals.ComputeNormals();
            return copy.Offset(-thickness, true) ?? throw new ArgumentException("Could not thicken the mesh");
        }

        using var brep = Brep.TryConvertBrep(input.Duplicate()) ?? throw new ArgumentException("Expected a surface");
        if (brep.Faces.Count == 1)
        {
            var shell = Brep.CreateFromOffsetFace(brep.Faces[0], thickness, tolerance, false, true);
            if (shell is { IsValid: true, IsSolid: true }) return shell;
            shell?.Dispose();
        }
        var shells = Brep.CreateOffsetBrep(brep, thickness, true, true, tolerance, out var blends, out var walls);
        foreach (var piece in walls ?? []) piece.Dispose();
        foreach (var piece in blends ?? []) piece.Dispose();
        if (shells is [{ IsValid: true, IsSolid: true } closed]) return closed;
        foreach (var piece in shells ?? []) piece.Dispose();
        throw new ArgumentException("Could not make a closed offset. Try a smaller thickness or reverse the direction");
    }

    static ConvertedSolid Convert(RhinoDoc doc, RhinoObject obj, int available, double thickness)
    {
        var id = obj.Id;
        double tolerance = doc.ModelAbsoluteTolerance;
        using var shell = IsOpen(obj.Geometry) ? Thicken(obj.Geometry, thickness, tolerance) : null;
        var geometry = shell ?? obj.Geometry;
        var solid = ConvertedSolid.Create(geometry, tolerance, out var frame);
        if (solid.Grid.Count > available) throw new InvalidOperationException("Not enough room in the viewport texture");
        var attributes = obj.Attributes.Duplicate();
        SdfUserText.WriteHeader(attributes, geometry is Mesh ? MeshType : SdfType, frame, doc.ModelUnitSystem);
        SdfUserText.ClearLinear(attributes);
        solid.Write(attributes);
        SdfUserText.WriteDefaultColor(attributes);
        attributes.DeleteUserString(FrepMeshCommand.BakedKey);
        using var original = shell == null ? null : obj.Attributes.Duplicate();
        if (!doc.Objects.ModifyAttributes(id, attributes, true)) throw new InvalidOperationException("Could not convert object");
        if (shell != null)
        {
            try
            {
                if (!doc.Objects.Replace(id, shell, false)) throw new InvalidOperationException("Could not replace the open geometry");
            }
            catch
            {
                doc.Objects.ModifyAttributes(id, original, true);
                throw;
            }
        }
        return solid;
    }

    public static bool TransformSdf(ObjectAttributes attributes, Transform xform, out string? reason)
    {
        if (!SdfUserText.TryReadFrame(attributes, out var frame))
        {
            reason = "Missing conversion frame";
            return false;
        }
        return SdfTransforms.CommitAffine(attributes, frame, xform, FFunctionCommand.IsUnitScale, out reason);
    }
}
