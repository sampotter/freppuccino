#! python3
import json
import os
import traceback

import System
import Rhino
import Rhino.Geometry as rg

HERE = os.path.dirname(os.path.abspath(__file__))
LABEL = os.environ.get("FREPPUCCINO_FIT_LABEL", "run")
OUT = os.path.join(HERE, "native", LABEL)
os.makedirs(OUT, exist_ok=True)
doc = Rhino.RhinoDoc.ActiveDoc


def clear():
    for o in list(doc.Objects.GetObjectList(Rhino.DocObjects.ObjectEnumeratorSettings())):
        doc.Objects.Delete(o.Id, True)


def periodic(pts):
    return rg.NurbsCurve.Create(True, 3, [rg.Point3d(x, y, 0) for x, y in pts])


def bezier_closed(spans):
    pc = rg.PolyCurve()
    for cps in spans:
        pc.Append(rg.BezierCurve([rg.Point3d(x, y, 0) for x, y in cps]).ToNurbsCurve())
    return pc


def asm():
    return next(x for x in System.AppDomain.CurrentDomain.GetAssemblies() if x.GetName().Name == "Freppuccino")


def profile_of(obj_id):
    a = asm()
    data = a.GetType("Freppuccino.Scene.FrepScene").GetMethod("Get").Invoke(None, [doc])
    for prim in data.Primitives:
        if prim.Profile is not None:
            loops = prim.Profile.Loops
            arcs = sum(1 for l in loops for s in l if s.Bulge != 0)
            return {"segments": prim.Profile.SegmentCount, "arcs": arcs, "loops": loops.Count, "hash": prim.Profile.Hash}
    return None


def wait_compiled(v):
    a = asm()
    flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static
    field = a.GetType("Freppuccino.Gpu.GpuBackends").GetField("d3d11", flags)
    scene = a.GetType("Freppuccino.Scene.FrepScene")
    sw = System.Diagnostics.Stopwatch.StartNew()
    while sw.Elapsed.TotalSeconds < 300:
        v.Redraw()
        Rhino.RhinoApp.Wait()
        gpu = field.GetValue(None)
        prog = scene.GetMethod("Get").Invoke(None, [doc]).Program
        if gpu is not None and prog is not None and not gpu.Building(prog):
            return {"compile_wait_s": sw.Elapsed.TotalSeconds, "hash": str(prog.Hash), "error": gpu.CompileError(prog)}
        System.Threading.Thread.Sleep(100)
    return {"compile_wait_s": sw.Elapsed.TotalSeconds, "timeout": True}


def extrude(curves, tol):
    clear()
    doc.ModelAbsoluteTolerance = tol
    doc.Objects.UnselectAll()
    for c in curves:
        doc.Objects.Select(doc.Objects.AddCurve(c))
    before = set(o.Id for o in doc.Objects)
    Rhino.RhinoApp.ClearCommandHistoryWindow()
    sw = System.Diagnostics.Stopwatch.StartNew()
    ok = Rhino.RhinoApp.RunScript("_FExtrude 1", False)
    sw.Stop()
    hist = [l for l in (Rhino.RhinoApp.CommandHistoryWindowText or "").splitlines() if "FExtrude" in l]
    new = [o.Id for o in doc.Objects if o.Id not in before]
    doc.Views.Redraw()
    Rhino.RhinoApp.Wait()
    return {"ran": ok, "ids": [str(i) for i in new], "command_ms": sw.Elapsed.TotalMilliseconds, "created": len(new), "history": hist, "profile": profile_of(new[0]) if new else None}


def union_with_far_sphere(obj):
    before = set(o.Id for o in doc.Objects)
    Rhino.RhinoApp.RunScript("_FSphere 20,0,0 0.2", False)
    sph = [o.Id for o in doc.Objects if o.Id not in before]
    trees = asm().GetType("Freppuccino.Csg.FrepTrees")
    op = asm().GetType("Freppuccino.Csg.FrepOp")
    operand = asm().GetType("Freppuccino.Csg.FrepOperand")
    tree = trees.GetMethod("Get").Invoke(None, [doc])
    make = operand.GetMethod("Object")
    lst = System.Collections.Generic.List[operand]()
    lst.Add(make.Invoke(None, [System.Guid(obj)]))
    lst.Add(make.Invoke(None, [sph[0]]))
    add = next(m for m in tree.GetType().GetMethods() if m.Name == "Add" and len(m.GetParameters()) == 4)
    pair = add.Invoke(tree, [System.Enum.Parse(op, "Union"), System.Double(0.0), lst, None])
    trees.GetMethod("Set").Invoke(None, [doc, pair.GetType().GetField("Item1").GetValue(pair), "FUnion"])


def view_capture(name):
    v = doc.Views.Find("Perspective", False) or doc.Views.ActiveView
    doc.Views.ActiveView = v
    vp = v.ActiveViewport
    vp.DisplayMode = Rhino.Display.DisplayModeDescription.FindByName("Freppuccino")
    vp.SetCameraLocations(rg.Point3d(0, 0, 0.5), rg.Point3d(2.5, -3.2, 2.6))
    compiled = wait_compiled(v)
    for _ in range(5):
        v.Redraw()
        Rhino.RhinoApp.Wait()
    vc = Rhino.Display.ViewCapture()
    vc.Width = 1600
    vc.Height = 900
    bmp = vc.CaptureToBitmap(v)
    bmp.Save(os.path.join(OUT, name + ".png"), System.Drawing.Imaging.ImageFormat.Png)
    bmp.Dispose()
    return compiled


results = {}
try:
    profiles = json.load(open(os.path.join(HERE, "..", "bvh", "native", "profiles.json")))
    results["warmup"] = extrude([rg.Ellipse(rg.Plane.WorldXY, 2, 1).ToNurbsCurve()], 4e-5)
    for name, loops in profiles.items():
        results[name] = extrude([periodic(l) for l in loops], 2e-5)
        if name == "blob40":
            union_with_far_sphere(results[name]["ids"][0])
            Rhino.RhinoApp.RunScript("_FZebra", False)
            results[name]["zebra_compile"] = view_capture("blob40_zebra")
            Rhino.RhinoApp.RunScript("_FZebraOff", False)
    results["ellipse"] = extrude([rg.Ellipse(rg.Plane.WorldXY, 2, 1).ToNurbsCurve()], 4e-5)
    results["lens_corners"] = extrude([bezier_closed([[(-1, 0), (-0.5, 0.8), (0.5, 0.8), (1, 0)], [(1, 0), (0.5, -0.6), (-0.5, -0.6), (-1, 0)]])], 2e-5)
    results["zero_end_leg"] = extrude([bezier_closed([[(-1, 0), (-1, 0), (0, 1.2), (1, 0)], [(1, 0), (0.5, -0.6), (-0.5, -0.6), (-1, 0)]])], 2e-5)
    outer = periodic(profiles["blob12"][0])
    centre = rg.Point3d(0.55, 0.1, 0)
    ok, t = outer.ClosestPoint(centre)
    high = rg.NurbsCurve.Create(True, 25, [rg.Point3d(1.3 * System.Math.Cos(6.283185307179586 * i / 30), System.Math.Sin(6.283185307179586 * i / 30) * (1 + 0.2 * System.Math.Sin(4 * 6.283185307179586 * i / 30)), 0) for i in range(30)])
    results["degree25_forces_retry"] = extrude([high], 2e-5) if high is not None else {"error": "degree 25 curve not created"}
    for factor in [0.3, 0.6, 1.2, 3.0]:
        gap = factor * 2e-5
        r = outer.PointAt(t).DistanceTo(centre) - gap
        results["narrow_gap_%g" % factor] = extrude([periodic(profiles["blob12"][0]), rg.ArcCurve(rg.Circle(centre, r))], 2e-5)
except Exception:
    results["error"] = traceback.format_exc()
with open(os.path.join(OUT, "results.json"), "w") as f:
    json.dump(results, f, indent=2)
if os.environ.get("FREPPUCCINO_FIT_EXIT") == "1":
    doc.Modified = False
    Rhino.RhinoApp.RunScript("_-Exit", False)
