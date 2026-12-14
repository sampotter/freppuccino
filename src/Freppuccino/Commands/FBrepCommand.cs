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
public class FBrepCommand : Command
{
    public const string SdfType = "sdBrep";
    public override string EnglishName => "FBrep";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
        using var go = new GetObject();
        go.SetCommandPrompt("Select closed solids to convert to F-reps in place");
        go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion;
        go.SubObjectSelect = false;
        go.SetCustomGeometryFilter((o, _, _) => SdfUserText.ReadType(o.Attributes) == null);
        if (go.GetMultiple(1, 0) != GetResult.Object) return go.CommandResult();
        int available = ProfileAtlas.MaxTexels - (FrepScene.Committed(doc).Atlas?.Texture.Texels.Length ?? 0) / 4;
        var solids = new List<BrepSolid>();
        for (int i = 0; i < go.ObjectCount; i++)
        {
            var obj = go.Object(i).Object();
            try
            {
                var sw = Stopwatch.StartNew();
                var solid = Convert(doc, obj, available);
                available -= solid.Grid.Count;
                solids.Add(solid);
                RhinoApp.WriteLine($"FBrep: {solid.Field.TriangleCount:N0} triangles, {solid.Grid.Count * 16 / 1048576.0:F1} MiB viewport field in {sw.Elapsed.TotalSeconds:F2} s.");
                if (solid.Grid.Depth < Meshing.SolidGrid.MaxDepth)
                    RhinoApp.WriteLine($"FBrep: reduced viewport resolution to fit memory. Finest cell {solid.Grid.Step / (1 << solid.Grid.Depth):G4} {doc.ModelUnitSystem}.");
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine($"FBrep: skipped {obj.Id}. {ex.Message}.");
            }
        }
        doc.Views.Redraw();
        return solids.Count > 0 ? Result.Success : Result.Failure;
    }

    static BrepSolid Convert(RhinoDoc doc, RhinoObject obj, int available)
    {
        using var brep = Brep.TryConvertBrep(obj.Geometry.Duplicate()) ?? throw new ArgumentException("Expected a Brep");
        var solid = BrepSolid.Create(brep, doc.ModelAbsoluteTolerance, out var frame);
        if (solid.Grid.Count > available) throw new InvalidOperationException("Not enough room in the viewport texture");
        var attributes = obj.Attributes.Duplicate();
        SdfUserText.WriteHeader(attributes, SdfType, frame, doc.ModelUnitSystem);
        SdfUserText.ClearLinear(attributes);
        solid.Write(attributes);
        SdfUserText.WriteDefaultColor(attributes);
        if (!doc.Objects.ModifyAttributes(obj.Id, attributes, true)) throw new InvalidOperationException("Could not convert object");
        return solid;
    }

    public static bool TransformSdf(ObjectAttributes attributes, Transform xform, out string? reason)
    {
        if (!SdfUserText.TryReadFrame(attributes, out var frame))
        {
            reason = "Missing Brep frame";
            return false;
        }
        return SdfTransforms.CommitAffine(attributes, frame, xform, FFunctionCommand.IsUnitScale, out reason);
    }
}
