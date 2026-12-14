using Freppuccino.Sdf;
using Rhino;
using Rhino.Collections;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace Freppuccino.Scene;

internal sealed class ExtrusionHeightEdit : IDisposable
{
    static readonly Dictionary<uint, ExtrusionHeightEdit> previews = [];
    readonly Transform world, inverse;
    readonly uint serial;
    TransformObjectList? feedback;

    public Guid Id { get; }
    public uint Document { get; }
    public double Original { get; }
    public double Height { get; private set; }
    public Transform Placement => Scale(Height);

    ExtrusionHeightEdit(RhinoDoc doc, RhinoObject obj, Transform world, Transform inverse, double height)
    {
        Document = doc.RuntimeSerialNumber;
        Id = obj.Id;
        serial = obj.RuntimeSerialNumber;
        this.world = world;
        this.inverse = inverse;
        Height = Original = height;
    }

    public static ExtrusionHeightEdit? Start(RhinoDoc doc, RhinoObject obj)
    {
        if (obj.Geometry is not Brep || obj.HasDynamicTransform ||
            !SdfUserText.TryReadFloat(obj.Attributes, "h", out var h) || h <= 0 ||
            !SdfUserText.TryReadFrame(obj.Attributes, out var frame)) return null;
        var world = Transform.PlaneToPlane(Plane.WorldXY, frame);
        var linear = SdfUserText.ReadLinear(obj.Attributes, out var x, out var y, out var z);
        if (linear == SdfUserText.LinearState.Invalid) return null;
        if (linear == SdfUserText.LinearState.Valid)
            world = FrepPrimitives.FrameToBasis(frame, new SdfBasis(x, y, z)) * world;
        var primary = Selection.FrepSelection.Structure(doc).Instances.FirstOrDefault(i => i.Object == obj.Id);
        if (primary != null) world = primary.T * world;
        return world.TryGetInverse(out var inverse) ? new(doc, obj, world, inverse, h) : null;
    }

    public bool Matches(RhinoObject obj) => serial == obj.RuntimeSerialNumber;

    public static ExtrusionHeightEdit? PreviewOf(RhinoObject obj) => previews.GetValueOrDefault(obj.RuntimeSerialNumber);

    Transform Scale(double height)
    {
        var scale = Transform.Identity;
        scale.M22 = height / Original;
        return world * scale * inverse;
    }

    public void Preview(RhinoObject obj, double height, bool frepMode)
    {
        previews[serial] = this;
        Height = height;
        if (frepMode) return;
        if (feedback == null)
        {
            feedback = new TransformObjectList();
            feedback.Add(obj);
            feedback.DisplayFeedbackEnabled = true;
        }
        feedback.UpdateDisplayFeedbackTransform(Placement);
    }

    public Brep? Resize(Brep source, double height)
    {
        var copy = source.DuplicateBrep();
        if (copy.Transform(Scale(height)) && copy.IsValid && copy.IsSolid) return copy;
        copy.Dispose();
        return null;
    }

    public void Dispose()
    {
        previews.Remove(serial);
        if (feedback == null) return;
        feedback.DisplayFeedbackEnabled = false;
        feedback.Dispose();
        feedback = null;
    }
}
