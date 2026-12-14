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
RUNS = int(os.environ.get("FREPPUCCINO_BENCH_RUNS", "3"))
W, H = 1600, 900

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
    trees = asm().GetType("Freppuccino.Csg.FrepTrees")
    empty = asm().GetType("Freppuccino.Csg.FrepTree").GetField("Empty").GetValue(None)
    trees.GetMethod("Set").Invoke(None, [doc, empty, "bench reset"])
    doc.Views.Redraw()


def set_tree_off(off):
    a = asm()
    a.GetType("Freppuccino.Shaders.FrepShaderGen").GetField("DisableTree").SetValue(None, off)
    a.GetType("Freppuccino.Scene.FrepScene").GetMethod("MarkDirty").Invoke(None, [])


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
    if not v.Floating:
        v.Floating = True
    for _ in range(4):
        vp = v.ActiveViewport
        dw, dh = W - vp.Size.Width, H - vp.Size.Height
        if dw == 0 and dh == 0:
            break
        v.Size = System.Drawing.Size(v.Size.Width + dw, v.Size.Height + dh)
        Rhino.RhinoApp.Wait()
    vp = v.ActiveViewport
    mode = Rhino.Display.DisplayModeDescription.FindByName("Freppuccino")
    vp.DisplayMode = mode
    vp.SetCameraLocations(rg.Point3d(1.2, 0, 0.5), rg.Point3d(7, -9, 6))
    vp.Camera35mmLensLength = 50
    doc.Views.Redraw()
    return v


def frustum(vp):
    try:
        r = vp.GetFrustum()
        return [float(x) for x in r[1:]]
    except Exception as e:
        return str(e)


def adapter():
    import ctypes
    a = asm()
    flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static
    gpu = a.GetType("Freppuccino.Gpu.GpuBackends").GetField("d3d11", flags).GetValue(None)
    if gpu is None:
        return None
    inst = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance
    dev = int(gpu.GetType().GetField("device", inst).GetValue(gpu).ToInt64())
    if dev == 0:
        return None

    def method(obj, index, *argtypes):
        vtbl = ctypes.cast(obj, ctypes.POINTER(ctypes.c_void_p))[0]
        fn = ctypes.cast(vtbl, ctypes.POINTER(ctypes.c_void_p))[index]
        return ctypes.WINFUNCTYPE(ctypes.c_long, ctypes.c_void_p, *argtypes)(fn)

    class GUID(ctypes.Structure):
        _fields_ = [("a", ctypes.c_uint32), ("b", ctypes.c_uint16), ("c", ctypes.c_uint16), ("d", ctypes.c_ubyte * 8)]

    class DESC(ctypes.Structure):
        _fields_ = [("Description", ctypes.c_wchar * 128), ("VendorId", ctypes.c_uint), ("DeviceId", ctypes.c_uint),
                    ("SubSysId", ctypes.c_uint), ("Revision", ctypes.c_uint), ("DedicatedVideoMemory", ctypes.c_size_t),
                    ("DedicatedSystemMemory", ctypes.c_size_t), ("SharedSystemMemory", ctypes.c_size_t),
                    ("LuidLow", ctypes.c_uint32), ("LuidHigh", ctypes.c_int32)]

    iid = GUID(0x54ec77fa, 0x1377, 0x44e6, (ctypes.c_ubyte * 8)(0x8c, 0x32, 0x88, 0xfd, 0x5f, 0x44, 0xc8, 0x4c))
    dxgi = ctypes.c_void_p()
    hr = method(dev, 0, ctypes.POINTER(GUID), ctypes.POINTER(ctypes.c_void_p))(dev, ctypes.byref(iid), ctypes.byref(dxgi))
    if hr != 0:
        return {"error": "QueryInterface IDXGIDevice %x" % (hr & 0xffffffff)}
    ad = ctypes.c_void_p()
    hr = method(dxgi.value, 7, ctypes.POINTER(ctypes.c_void_p))(dxgi.value, ctypes.byref(ad))
    method(dxgi.value, 2)(dxgi.value)
    if hr != 0:
        return {"error": "GetAdapter %x" % (hr & 0xffffffff)}
    d = DESC()
    hr = method(ad.value, 8, ctypes.POINTER(DESC))(ad.value, ctypes.byref(d))
    method(ad.value, 2)(ad.value)
    if hr != 0:
        return {"error": "GetDesc %x" % (hr & 0xffffffff)}
    return {"description": d.Description, "vendor": "%04x" % d.VendorId, "device": "%04x" % d.DeviceId,
            "dedicated_mb": d.DedicatedVideoMemory // (1 << 20), "luid": "%08x:%08x" % (d.LuidHigh & 0xffffffff, d.LuidLow)}


def describe(prog_only=False):
    a = asm()
    flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static
    gb = a.GetType("Freppuccino.Gpu.GpuBackends")
    backends = {n: (gb.GetField(n, flags).GetValue(None) is not None) for n in ["d3d11", "gl", "metal"]}
    data = a.GetType("Freppuccino.Scene.FrepScene").GetMethod("Get").Invoke(None, [doc])
    try:
        ad = adapter()
    except Exception as e:
        ad = {"error": str(e)}
    out = {"adapter": ad, "backends": backends, "program": str(data.Program.Hash) if data.Program else None, "profiles": []}
    out["primitive_kinds"] = [str(pr.Kind) for pr in data.Primitives]
    tr = asm().GetType("Freppuccino.Csg.FrepTrees").GetMethod("Get").Invoke(None, [doc])
    out["csg"] = {"next_id": tr.NextId, "nodes": [str(n.Id) + ":" + str(n.Op) for n in tr.Nodes]}
    ids = data.GetType().GetProperty("Ids")
    out["ids"] = [str(i) for i in ids.GetValue(data)] if ids else None
    atlas = data.Atlas
    if atlas is not None:
        out["atlas_height"] = atlas.Texture.Height
        tp = atlas.GetType().GetProperty("Tree")
        out["atlas_tree"] = bool(tp.GetValue(atlas)) if tp else None
    inst = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
    for prim in data.Primitives:
        pr = prim.Profile
        if pr is None:
            continue
        f = pr.Field
        e = {"hash": pr.Hash, "segments": f.SegmentCount, "grid": [f.Nx, f.Ny], "max_list": f.MaxList}
        for name in ["NodeCount"]:
            pp = f.GetType().GetProperty(name)
            e[name] = pp.GetValue(f) if pp else None
        for name in ["cpuTree", "gpuTree"]:
            ff = f.GetType().GetField(name, inst)
            e[name] = bool(ff.GetValue(f)) if ff else None
        out["profiles"].append(e)
    return out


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
    vc.Width = W
    vc.Height = H
    bmp = vc.CaptureToBitmap(v)
    path = os.path.join(OUT, name + ".png")
    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png)
    bmp.Dispose()
    return path


results = {"label": LABEL, "scenes": {}, "plugin": [str(x.GetName().Version) + " " + x.Location for x in System.AppDomain.CurrentDomain.GetAssemblies() if x.GetName().Name == "Freppuccino"]}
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
            only = os.environ.get("FREPPUCCINO_BENCH_ONLY")
            if only and "%s_%s" % (name, scene) not in only.split(","):
                continue
            for attempt in range(64):
                clear()
                ext = extrude([c.DuplicateCurve() for c in curves], 1.0)
                sph = None
                if scene in ("b", "c"):
                    sph = sphere(bb.Max.X + 2 * size, 0, 0.5, 0.5 * size)
                if not ext or (scene in ("b", "c") and not sph):
                    raise Exception("object creation failed in %s_%s" % (name, scene))
                if not sph or ext[0].CompareTo(sph[0]) < 0:
                    break
            else:
                raise Exception("extrusion never sorted before the sphere in %s_%s" % (name, scene))
            if scene == "c" and ext and sph:
                union(ext[0], sph[0], 0.3)
            order_attempts = attempt + 1
            v = view()
            vp = v.ActiveViewport
            entry = {"tolerance": doc.ModelAbsoluteTolerance, "size": size, "objects": len(list(doc.Objects)),
                     "viewport_px": [vp.Size.Width, vp.Size.Height], "extrusion_ids": [str(i) for i in ext], "order_attempts": order_attempts}
            entry["compile"] = wait_compiled(v)
            vp = v.ActiveViewport
            entry["viewport_px"] = [vp.Size.Width, vp.Size.Height]
            entry["camera"] = [list(vp.CameraLocation), list(vp.CameraTarget), vp.Camera35mmLensLength]
            entry["frustum"] = frustum(vp)
            entry["scene"] = describe()
            if entry["viewport_px"] != [W, H]:
                raise Exception("viewport %s, expected %dx%d" % (entry["viewport_px"], W, H))
            entry["image"] = capture(v, "%s_%s" % (name, scene))
            prog = asm().GetType("Freppuccino.Scene.FrepScene").GetMethod("Get").Invoke(None, [doc]).Program
            with open(os.path.join(OUT, "%s_%s.frag" % (name, scene)), "w", encoding="utf-8", newline="\n") as ff:
                ff.write(str(prog.Fragment))
            entry["speed"] = maxspeed(v)
            if os.environ.get("FREPPUCCINO_BENCH_TOGGLE") == "1":
                entry["toggle"] = []
                for off in (True, False, True):
                    set_tree_off(off)
                    c = wait_compiled(v)
                    entry["toggle"].append({"tree_off": off, "hash": c.get("hash"), "speed": maxspeed(v)})
                set_tree_off(False)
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
