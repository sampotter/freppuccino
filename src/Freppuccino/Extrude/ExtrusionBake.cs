using Freppuccino.Commands;
using Freppuccino.Scene;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace Freppuccino.Extrude;

internal static class ExtrusionBake
{
    public static void Bake(RhinoDoc doc, ObjectAttributes attributes, SdPrimitive extrusion, bool solid)
    {
        var data = attributes.UserDictionary;
        var tolerance = data.GetDouble(FExtrudeCommand.ToleranceKey, doc.ModelAbsoluteTolerance);
        var h = extrusion.P.X;
        var loops = Profile(attributes, extrusion, tolerance);
        var place = Transform.PlaneToPlane(Plane.WorldXY, extrusion.Frame);
        if (extrusion.Basis is { } basis) place = FrepPrimitives.FrameToBasis(extrusion.Frame, basis) * place;
        double z = !solid && data.GetBool(FExtrudeCommand.BothSidesKey, false) ? 0 : -h;
        var start = new Point3d(0, 0, z);
        foreach (var c in loops)
            if (z != 0 && !c.Translate(0, 0, z)) throw new InvalidOperationException("Could not position the profile.");
        GeometryBase[] output;
        if (solid)
        {
            var brep = ExtrudeBuilder.CreateBrep(loops, start, new Point3d(0, 0, h), tolerance);
            if (brep is not { IsSolid: true }) throw new InvalidOperationException("Could not create a closed Brep from the profile.");
            output = [brep];
        }
        else output = place.SimilarityType == TransformSimilarityType.NotSimilarity
            ? loops.Select(c => c.ToNurbsCurve()).ToArray()
            : loops;

        var geometry = output.Select(g => Placement.Mapped(g, place)).ToArray();
        foreach (var g in geometry)
        {
            if (g is not { IsValid: true } || g is Brep { IsSolid: false }) throw new InvalidOperationException("Invalid extrusion geometry after placement.");
            if (g is Brep { SolidOrientation: BrepSolidOrientation.Inward } b) b.Flip();
        }

        var ids = new List<Guid>();
        uint undo = doc.UndoRecordingIsActive ? 0 : doc.BeginUndoRecord(solid ? "Bake extrusion Brep" : "Bake extrusion curves");
        try
        {
            foreach (var g in geometry)
            {
                var id = doc.Objects.Add(g!);
                if (id == Guid.Empty) throw new InvalidOperationException("Could not add the baked geometry to the document.");
                ids.Add(id);
            }
            doc.Objects.UnselectAll();
            foreach (var id in ids) doc.Objects.Select(id);
        }
        catch
        {
            foreach (var id in ids) doc.Objects.Delete(id, true);
            throw;
        }
        finally
        {
            if (undo != 0) doc.EndUndoRecord(undo);
            doc.Views.Redraw();
        }
    }

    static Curve[] Profile(ObjectAttributes attributes, SdPrimitive extrusion, double tolerance)
    {
        var data = attributes.UserDictionary;
        var profile = extrusion.Profile!;
        if (data.TryGetValue(FExtrudeCommand.SourceKey, out var raw) && raw is IEnumerable<GeometryBase> stored)
        {
            var curves = stored.OfType<Curve>().ToArray();
            if (curves.Length > 0)
            {
                try
                {
                    if (data.TryGetPlane(FExtrudeCommand.SourceFrameKey, out var plane) ||
                        RecoverPlane(curves, profile, tolerance, out plane))
                    {
                        var closed = ExtrudeBuilder.ClosedLoops(curves, plane, tolerance, out _);
                        var loops = ExtrudeBuilder.EvenOddRegions(closed, plane, tolerance, out _);
                        var local = Transform.PlaneToPlane(plane, Plane.WorldXY);
                        return loops.Select(r =>
                        {
                            if (!r.Curve.Transform(local)) throw new ExtrudeBuildException("Could not align the profile.");
                            return r.Curve;
                        }).ToArray();
                    }
                }
                catch (ExtrudeBuildException) { }
            }
        }
        RhinoApp.WriteLine("Freppuccino: baking the stored line and arc profile.");
        return profile.Loops.Select(loop => (Curve)ProfileGeometry.LoopCurve(loop, Plane.WorldXY)).ToArray();
    }

    static bool RecoverPlane(Curve[] curves, ExtrudeProfile profile, double tolerance, out Plane plane)
    {
        plane = ExtrudeBuilder.CurvesPlane(curves, tolerance);
        foreach (var direction in new[] { plane.ZAxis, -plane.ZAxis })
        {
            foreach (double height in new[] { 1.0, -1.0 })
            {
                var rebuilt = ExtrudeBuilder.Build(curves, height, true, tolerance, direction);
                if (rebuilt.Profile.Hash != profile.Hash) continue;
                plane = rebuilt.Frame;
                return true;
            }
        }
        return false;
    }
}
