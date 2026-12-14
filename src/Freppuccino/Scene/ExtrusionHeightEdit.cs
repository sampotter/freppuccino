using Freppuccino.Sdf;
using Rhino;
using Rhino.Collections;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace Freppuccino.Scene;

internal sealed class ExtrusionHeightEdit : IDisposable
{
    public const string DirectionKey = "Freppuccino.ExtrudeDirection";
    static readonly Dictionary<uint, ExtrusionHeightEdit> previews = [];
    readonly int sign;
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
        sign = Sign(obj.Attributes);
        this.world = world;
        this.inverse = inverse;
        Height = Original = height;
    }

    public static string Direction(ObjectAttributes attributes)
    {
        var data = attributes.UserDictionary;
        if (data.TryGetValue(DirectionKey, out var stored) && stored is string mode && IsDirection(mode)) return mode;
        return data.GetBool(Commands.FExtrudeCommand.BothSidesKey, true) ? "both" : "forward";
    }

    public static bool IsDirection(string mode) => mode is "reverse" or "both" or "forward";

    static int Sign(ObjectAttributes attributes) => Direction(attributes) switch
    {
        "forward" => 1,
        "reverse" => -1,
        _ => 0,
    };

    static Plane Shift(Plane frame, Vector3d axis, double distance)
    {
        frame.Origin += axis * distance;
        return frame;
    }

    public SdPrimitive PreviewPrimitive(SdPrimitive p) => p with
    {
        Frame = Shift(p.Frame, p.Basis?.Z ?? p.Frame.ZAxis, sign * (Height - Original)),
        P = new Vector3d(Height, 0, 0),
    };

    public static void WriteHeight(ObjectAttributes attributes, double height)
    {
        if (SdfUserText.TryReadFloat(attributes, "h", out var original) &&
            SdfUserText.TryReadFrame(attributes, out var frame))
        {
            var delta = Sign(attributes) * (height - original);
            var axis = SdfUserText.TryReadLinear(attributes, out _, out _, out var z) ? z : frame.ZAxis;
            if (delta != 0) SdfUserText.WriteFrame(attributes, Shift(frame, axis, delta));
        }
        SdfUserText.WriteFloat(attributes, "h", height);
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
        scale.M23 = sign * (height - Original);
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
