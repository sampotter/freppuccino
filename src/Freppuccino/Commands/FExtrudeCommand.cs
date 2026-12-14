using System.Runtime.InteropServices;
using Freppuccino.Extrude;
using Freppuccino.Sdf;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace Freppuccino.Commands;

[Guid("5b0c7f8e-3a51-4f0e-9d2c-7e4a1b6c9f21")]
public class FExtrudeCommand : Command
{
    public const string SdfType = "sdExtrude";
    public const string ProfileKey = "Freppuccino.ExtrudeProfile";
    internal const string SourceFrameKey = "Freppuccino.ExtrudeSourceFrame";
    internal const string BothSidesKey = "Freppuccino.ExtrudeBothSides";
    public const string SourceKey = "Freppuccino.ExtrudeSource";
    public const string ToleranceKey = "Freppuccino.ExtrudeTolerance";
    public const string DeviationKey = "Freppuccino.ExtrudeDeviation";
    const string HashKey = "profile";

    static double lastHeight = 10;
    static bool bothSides, deleteInput;

    public override string EnglishName => "FExtrude";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
        double tol = doc.ModelAbsoluteTolerance;
        var go = new GetObject();
        go.SetCommandPrompt("Select closed planar curves to extrude");
        go.GeometryFilter = ObjectType.Curve;
        go.SubObjectSelect = false;
        go.GroupSelect = true;
        var optBoth = new OptionToggle(bothSides, "No", "Yes");
        var optDelete = new OptionToggle(deleteInput, "No", "Yes");
        var optTol = new OptionDouble(tol, 1e-9, 1e6);
        while (true)
        {
            go.ClearCommandOptions();
            go.AddOptionToggle("BothSides", ref optBoth);
            go.AddOptionToggle("DeleteInput", ref optDelete);
            go.AddOptionDouble("Tolerance", ref optTol);
            var r = go.GetMultiple(1, 0);
            if (r == GetResult.Option) continue;
            if (r != GetResult.Object) return go.CommandResult();
            break;
        }
        bothSides = optBoth.CurrentValue;
        deleteInput = optDelete.CurrentValue;
        tol = optTol.CurrentValue;

        var curves = new List<Curve>();
        var ids = new List<Guid>();
        for (int i = 0; i < go.ObjectCount; i++)
        {
            if (go.Object(i).Curve() is { } c)
            {
                curves.Add(c.DuplicateCurve());
                ids.Add(go.Object(i).ObjectId);
            }
        }

        Plane plane;
        try { plane = ExtrudeBuilder.CurvesPlane(curves, tol); }
        catch (ExtrudeBuildException ex)
        {
            RhinoApp.WriteLine($"FExtrude: {ex.Message}.");
            return Result.Failure;
        }
        var view = doc.Views.ActiveView;
        if (view != null && plane.ZAxis * view.ActiveViewport.ConstructionPlane().ZAxis < 0) plane.Flip();
        var area = AreaMassProperties.Compute(curves.Where(c => c.IsClosed).ToList());
        var basePoint = area?.Centroid ?? plane.Origin;
        basePoint = plane.ClosestPoint(basePoint);

        var wires = PreviewWires(curves, plane);
        Result rc;
        double height;
        try
        {
            rc = FrepInput.GetLength("FExtrude", "Extrusion height", basePoint, lastHeight,
                p => (p - basePoint) * plane.ZAxis,
                gp => gp.Constrain(new Line(basePoint, basePoint + plane.ZAxis)),
                (dp, p, h, color) => DrawPreview(dp, wires, plane.ZAxis, h, bothSides, color),
                out height, out _);
        }
        finally
        {
            foreach (var c in wires.Loops) c.Dispose();
        }
        if (rc != Result.Success) return rc;
        lastHeight = height;

        ExtrudeInput built;
        try { built = ExtrudeBuilder.Build(curves, height, bothSides, tol, plane.ZAxis); }
        catch (ExtrudeBuildException ex)
        {
            RhinoApp.WriteLine($"FExtrude: {ex.Message}.");
            return Result.Failure;
        }
        catch (Exception ex)
        {
            RhinoApp.WriteLine($"FExtrude: profile preparation failed: {ex.Message}");
            return Result.Failure;
        }

        var brep = ExtrudeBuilder.CreateBrep(built.Frame, built.HalfHeight, built.Profile, tol);
        var result = FrepInput.AddPrimitive(doc, "FExtrude", "extrusion", brep, a =>
        {
            WriteSdf(a, built.Frame, built.HalfHeight, built.Profile, doc.ModelUnitSystem);
            WriteSource(a, built, curves, bothSides);
        });
        if (result != Result.Success) return result;
        RhinoApp.WriteLine($"FExtrude: {built.Profile.SegmentCount} line/arc segments in {built.Profile.Loops.Count} loop(s), deviation bound {built.MaxDeviation:G3} (tolerance {tol:G3}).");
        if (built.ChordRetry != null) RhinoApp.WriteLine($"FExtrude: arc fitting was not used ({built.ChordRetry}); the free-form curves were converted to lines.");
        else if (built.FallbackPieces > 0) RhinoApp.WriteLine($"FExtrude: {built.FallbackPieces} free-form piece(s) were converted to lines instead of arcs; they can show facets.");
        if (built.JointResidual > 0) RhinoApp.WriteLine($"FExtrude: largest tangent mismatch between fitted arcs {built.JointResidual:G2} rad.");
        var size = built.Profile.Bounds2d().Diagonal;
        if (Math.Max(size.X, size.Y) * 1e-6 > tol)
            RhinoApp.WriteLine($"FExtrude: the tolerance is finer than the viewport can show for a profile this size (about {Math.Max(size.X, size.Y) * 1e-6:G2}); meshing stays exact.");
        if (deleteInput)
        {
            foreach (var id in ids) doc.Objects.Delete(id, true);
            doc.Views.Redraw();
        }
        return Result.Success;
    }

    sealed record Wires(List<Curve> Loops, List<Point3d> Seams);

    static Wires PreviewWires(List<Curve> curves, Plane plane)
    {
        var loops = new List<Curve>();
        var seams = new List<Point3d>();
        foreach (var c in curves)
        {
            var flat = Curve.ProjectToPlane(c, plane) ?? c.DuplicateCurve();
            loops.Add(flat);
            seams.Add(flat.PointAtStart);
            if (!flat.IsClosed) seams.Add(flat.PointAtEnd);
            double t0 = flat.Domain.Min;
            for (int i = 0; i < 256 && flat.GetNextDiscontinuity(Continuity.G1_locus_continuous, t0, flat.Domain.Max, out var t) && t > t0; i++)
            {
                seams.Add(flat.PointAt(t));
                t0 = t;
            }
        }
        return new Wires(loops, seams);
    }

    static void DrawPreview(Rhino.Display.DisplayPipeline dp, Wires wires, Vector3d axis, double h, bool bothSides, System.Drawing.Color color)
    {
        var top = axis * h;
        var bottom = bothSides ? -top : Vector3d.Zero;
        foreach (var offset in new[] { bottom, top })
        {
            dp.PushModelTransform(Transform.Translation(offset));
            try
            {
                foreach (var c in wires.Loops) dp.DrawCurve(c, color);
            }
            finally
            {
                dp.PopModelTransform();
            }
        }
        foreach (var p in wires.Seams) dp.DrawLine(p + bottom, p + top, color);
    }

    public static void WriteSdf(ObjectAttributes attributes, Plane frame, double halfHeight, ExtrudeProfile profile, UnitSystem units)
    {
        SdfUserText.WriteHeader(attributes, SdfType, frame, units);
        SdfUserText.WriteFloat(attributes, "h", halfHeight);
        attributes.SetUserString(SdfUserText.Prefix + HashKey, "sha256:" + profile.Hash);
        attributes.UserDictionary.Set(ProfileKey, profile.ToBytes());
    }

    internal static void WriteSource(ObjectAttributes attributes, ExtrudeInput built, IEnumerable<Curve> curves, bool bothSides)
    {
        WriteAccuracy(attributes, built.Tolerance, built.MaxDeviation);
        var plane = built.Frame;
        if (!bothSides) plane.Origin -= plane.ZAxis * built.HalfHeight;
        attributes.UserDictionary.Set(SourceFrameKey, plane);
        attributes.UserDictionary.Set(BothSidesKey, bothSides);
        attributes.UserDictionary.Set(SourceKey, curves.Cast<GeometryBase>());
    }

    public static void WriteAccuracy(ObjectAttributes attributes, double tolerance, double deviation)
    {
        attributes.UserDictionary.Set(ToleranceKey, tolerance);
        attributes.UserDictionary.Set(DeviationKey, deviation);
    }

    public static bool TryRead(ObjectAttributes attributes, out Plane frame, out double halfHeight, out ExtrudeProfile? profile)
    {
        profile = null;
        halfHeight = 0;
        if (!SdfUserText.TryReadFrame(attributes, out frame) || !SdfUserText.TryReadFloat(attributes, "h", out halfHeight)) return false;
        if (!attributes.UserDictionary.TryGetBytes(ProfileKey, out var bytes)) return false;
        profile = ExtrudeProfile.FromBytes(bytes);
        return profile != null && profile.SegmentCount > 0;
    }

    public static bool TransformSdf(ObjectAttributes attributes, Transform xform, out string? reason)
    {
        if (!SdfUserText.TryReadFrame(attributes, out var frame) || !SdfUserText.TryReadFloat(attributes, "h", out var h))
        {
            reason = "missing or unreadable SDF.Frame.* / SDF.h";
            return false;
        }
        return SdfTransforms.CommitAffine(attributes, frame, xform, scale =>
        {
            if (!TryAbsorbScale(h, scale, out var nh)) return false;
            SdfUserText.WriteFloat(attributes, "h", nh);
            return true;
        }, out reason);
    }

    public static bool TryAbsorbScale(double h, Vector3d scale, out double newH)
    {
        newH = h * scale.Z;
        return SdfTransforms.NearlyEqual(scale.X, 1) && SdfTransforms.NearlyEqual(scale.Y, 1) && newH > 0;
    }
}
