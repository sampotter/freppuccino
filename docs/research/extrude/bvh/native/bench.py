#! python3
import json
import os
import statistics
import traceback

import System
import Rhino
import Rhino.Geometry as rg

HERE = os.path.dirname(os.path.abspath(__file__))
LABEL = os.environ.get("FREPPUCCINO_BENCH_LABEL", "run")
OUT = os.path.join(HERE, "results", LABEL)
os.makedirs(OUT, exist_ok=True)
RUNS = 4

doc = Rhino.RhinoDoc.ActiveDoc
log = []


def note(s):
    log.append(s)
    Rhino.RhinoApp.WriteLine("bench: " + s)


def run(script):
    ok = Rhino.RhinoApp.RunScript(script, False)
    note("%s -> %s" % (script, ok))
    return ok


def clear():
    for o in list(doc.Objects.GetObjectList(Rhino.DocObjects.ObjectEnumeratorSettings())):
        doc.Objects.Delete(o.Id, True)
    doc.Views.Redraw()


def asm():
    return next(x for x in System.AppDomain.CurrentDomain.GetAssemblies() if x.GetName().Name == "Freppuccino")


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
            err = gpu.CompileError(prog)
            return {"compile_wait_s": sw.Elapsed.TotalSeconds, "hash": str(prog.Hash), "error": err}
        System.Threading.Thread.Sleep(100)
    return {"compile_wait_s": sw.Elapsed.TotalSeconds, "timeout": True}


def profile_curves(loops):
    curves = []
    for pts in loops:
        p = [rg.Point3d(x, y, 0) for x, y in pts]
        curves.append(rg.NurbsCurve.Create(True, 3, p))
    return curves


def native12():
    r = rg.Rectangle3d(rg.Plane.WorldXY, rg.Interval(-1, 1), rg.Interval(-0.7, 0.7)).ToNurbsCurve()
    rounded = rg.Curve.CreateFilletCornersCurve(r, 0.25, 1e-6, 1e-3)
    hole = rg.ArcCurve(rg.Circle(rg.Point3d(0.3, 0, 0), 0.2))
    slot = rg.Curve.CreateFilletCornersCurve(rg.Rectangle3d(rg.Plane.WorldXY, rg.Interval(-0.7, -0.2), rg.Interval(-0.15, 0.15)).ToNurbsCurve(), 0.149, 1e-6, 1e-3)
    return [rounded, hole, slot]


def extrude(curves, height):
    doc.Objects.UnselectAll()
    ids = [doc.Objects.AddCurve(c) for c in curves]
    for i in ids:
        doc.Objects.Select(i)
    before = set(o.Id for o in doc.Objects)
    run("_FExtrude %g" % height)
    new = [o.Id for o in doc.Objects if o.Id not in before]
    return new


def sphere(x, y, z, r):
    before = set(o.Id for o in doc.Objects)
    run("_FSphere %g,%g,%g %g" % (x, y, z, r))
    return [o.Id for o in doc.Objects if o.Id not in before]


def union(a, b, k):
    trees = asm().GetType("Freppuccino.Csg.FrepTrees")
    op = asm().GetType("Freppuccino.Csg.FrepOp")
    operand = asm().GetType("Freppuccino.Csg.FrepOperand")
    tree = trees.GetMethod("Get").Invoke(None, [doc])
    make = operand.GetMethod("Object")
    lst = System.Collections.Generic.List[operand]()
    lst.Add(make.Invoke(None, [a]))
    lst.Add(make.Invoke(None, [b]))
    union_op = System.Enum.Parse(op, "Union")
    add = next(m for m in tree.GetType().GetMethods() if m.Name == "Add" and len(m.GetParameters()) == 4)
    pair = add.Invoke(tree, [union_op, System.Double(k), lst, None])
    t = pair.GetType().GetField("Item1").GetValue(pair)
    trees.GetMethod("Set").Invoke(None, [doc, t, "FUnion"])


def view():
    v = doc.Views.Find("Perspective", False) or doc.Views.ActiveView
    doc.Views.ActiveView = v
    v.Maximized = True
    vp = v.ActiveViewport
    mode = Rhino.Display.DisplayModeDescription.FindByName("Freppuccino")
    vp.DisplayMode = mode
    vp.SetCameraLocations(rg.Point3d(1.2, 0, 0.5), rg.Point3d(7, -9, 6))
    vp.Camera35mmLensLength = 50
    doc.Views.Redraw()
    return v


def history_tail(n=12):
    text = Rhino.RhinoApp.CommandHistoryWindowText or ""
    return [l for l in text.splitlines() if l.strip()][-n:]


def maxspeed(v):
    times = []
    raw = []
    for i in range(RUNS):
        Rhino.RhinoApp.ClearCommandHistoryWindow()
        sw = System.Diagnostics.Stopwatch.StartNew()
        Rhino.RhinoApp.RunScript("_TestMaxSpeed", False)
        sw.Stop()
        tail = history_tail()
        raw.append({"wall_ms": sw.Elapsed.TotalMilliseconds, "history": tail})
        if i > 0:
            times.append(sw.Elapsed.TotalMilliseconds)
    return {"median_wall_ms_100_frames": statistics.median(times), "runs": raw}


def capture(v, name):
    vc = Rhino.Display.ViewCapture()
    vc.Width = 1600
    vc.Height = 900
    bmp = vc.CaptureToBitmap(v)
    path = os.path.join(OUT, name + ".png")
    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png)
    bmp.Dispose()
    return path


results = {"label": LABEL, "scenes": {}}
try:
    profiles = json.load(open(os.path.join(HERE, "profiles.json")))
    cases = [(k, profile_curves(v)) for k, v in profiles.items()] + [("native12", native12())]
    for name, curves in cases:
        bb = rg.BoundingBox.Empty
        for c in curves:
            bb.Union(c.GetBoundingBox(True))
        size = max(bb.Max.X - bb.Min.X, bb.Max.Y - bb.Min.Y)
        doc.ModelAbsoluteTolerance = 1e-5 * size
        for scene in ["a", "b", "c"]:
            clear()
            ext = extrude([c.DuplicateCurve() for c in curves], 1.0)
            if scene in ("b", "c"):
                sph = sphere(bb.Max.X + 2 * size, 0, 0.5, 0.5 * size)
                if scene == "c" and ext and sph:
                    union(ext[0], sph[0], 0.3)
            v = view()
            vp = v.ActiveViewport
            entry = {"tolerance": doc.ModelAbsoluteTolerance, "size": size, "objects": len(list(doc.Objects)),
                     "viewport_px": [vp.Size.Width, vp.Size.Height], "extrusion_ids": [str(i) for i in ext]}
            entry["compile"] = wait_compiled(v)
            entry["image"] = capture(v, "%s_%s" % (name, scene))
            entry["speed"] = maxspeed(v)
            results["scenes"]["%s_%s" % (name, scene)] = entry
            note("%s_%s %.1f ms/100 frames" % (name, scene, entry["speed"]["median_wall_ms_100_frames"]))
except Exception:
    results["error"] = traceback.format_exc()
results["log"] = log
with open(os.path.join(OUT, "results.json"), "w") as f:
    json.dump(results, f, indent=2)
if os.environ.get("FREPPUCCINO_BENCH_EXIT") == "1":
    doc.Modified = False
    Rhino.RhinoApp.RunScript("_-Exit", False)
