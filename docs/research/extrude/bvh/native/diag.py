#! python3
import json
import os
import traceback

import System
import Rhino

HERE = os.path.dirname(os.path.abspath(__file__))
src = open(os.path.join(HERE, "bench.py"), encoding="utf-8").read()
exec(src[:src.index("results = {")])
OUT = os.path.join(HERE, "results", os.environ.get("FREPPUCCINO_BENCH_LABEL", "diag"))
os.makedirs(OUT, exist_ok=True)
SELECTORS = [9, 5, 1, 2, 3, 4, 6, 7, 8, 11, 13, 14, 16, 18] + ([101, 102, 106] if os.environ.get("FREPPUCCINO_DIAG_RT") == "1" else [])
NAMES = {1: "seg_calls_all", 2: "node_visits", 3: "parity_scans", 4: "march_steps", 5: "hit", 6: "seg_calls_far", 7: "seg_calls_grid", 8: "seg_calls_march", 9: "calib"}


def set_diag(k):
    a = asm()
    a.GetType("Freppuccino.Shaders.FrepShaderGen").GetField("DiagCounter").SetValue(None, k)
    a.GetType("Freppuccino.Scene.FrepScene").GetMethod("MarkDirty").Invoke(None, [])


def grab(v):
    vc = Rhino.Display.ViewCapture()
    vc.Width = W
    vc.Height = H
    bmp = vc.CaptureToBitmap(v)
    rect = System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height)
    data = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb)
    n = data.Stride * bmp.Height
    arr = System.Array.CreateInstance(System.Byte, n)
    System.Runtime.InteropServices.Marshal.Copy(data.Scan0, arr, 0, n)
    stride = data.Stride
    bmp.UnlockBits(data)
    return bmp, bytes(arr), stride


def values(raw, stride, w, h):
    out = [0] * (w * h)
    for y in range(h):
        row = y * stride
        for x in range(w):
            i = row + 4 * x
            out[y * w + x] = raw[i + 2] + 256 * raw[i + 1] + 65536 * raw[i]
    return out


results = {"label": os.environ.get("FREPPUCCINO_BENCH_LABEL"), "scenes": {}}
try:
    profiles = json.load(open(os.path.join(HERE, "profiles.json")))
    cases = [(k, profile_curves(v)) for k, v in profiles.items()] + [("native12", native12())]
    only = os.environ.get("FREPPUCCINO_BENCH_ONLY")
    for name, curves in cases:
        bb = rg.BoundingBox.Empty
        for c in curves:
            bb.Union(c.GetBoundingBox(True))
        size = max(bb.Max.X - bb.Min.X, bb.Max.Y - bb.Min.Y)
        doc.ModelAbsoluteTolerance = 1e-5 * size
        for scene in ["a", "b", "c"]:
            key = "%s_%s" % (name, scene)
            if only and key not in only.split(","):
                continue
            set_diag(0)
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
            for o in doc.Objects:
                if o.ObjectType == Rhino.DocObjects.ObjectType.Curve:
                    doc.Objects.Hide(o.Id, True)
            v = view()
            vp = v.ActiveViewport
            vp.ConstructionGridVisible = False
            vp.ConstructionAxesVisible = False
            vp.WorldAxesVisible = False
            entry = {"compile": {}, "counters": {}, "order_attempts": order_attempts}
            entry["compile"]["shaded"] = wait_compiled(v)
            bmp, raw, stride = grab(v)
            bmp.Save(os.path.join(OUT, key + "_shaded.png"), System.Drawing.Imaging.ImageFormat.Png)
            w, h = bmp.Width, bmp.Height
            bmp.Dispose()
            hit = None
            entry["pixels"] = w * h
            for k in SELECTORS:
                set_tree_off(k >= 100)
                set_diag(k % 100)
                entry["compile"][str(k)] = wait_compiled(v)
                for attempt in range(50):
                    for _ in range(3):
                        v.Redraw()
                        Rhino.RhinoApp.Wait()
                    bmp, raw, stride = grab(v)
                    stamp = [raw[(h - 1) * stride + 4 * x + 2] + 256 * raw[(h - 1) * stride + 4 * x + 1] + 65536 * raw[(h - 1) * stride + 4 * x] for x in range(w)]
                    if all(sv == k % 100 for sv in stamp):
                        break
                    bmp.Dispose()
                    System.Threading.Thread.Sleep(200)
                else:
                    raise Exception("selector %d never reached the capture in %s" % (k, key))
                entry["compile"][str(k)]["capture_attempts"] = attempt + 1
                bmp.Save(os.path.join(OUT, "%s_d%d.png" % (key, k)), System.Drawing.Imaging.ImageFormat.Png)
                vals = values(raw, stride, bmp.Width, bmp.Height)
                bmp.Dispose()
                if k == 9:
                    top = sum(1 for y in range(h) for x in range(w) if vals[y * w + x] == x + 1600 * y)
                    bottom = sum(1 for y in range(h) for x in range(w) if vals[y * w + x] == x + 1600 * (h - 1 - y))
                    entry["calibration"] = {"exact_top_origin": top, "exact_bottom_origin": bottom, "pixels": w * h}
                    ok = [vals[i] == i % w + 1600 * (i // w) for i in range(w * h)]
                    entry["counted_pixels"] = sum(ok)
                    continue
                if k == 5:
                    hit = [vv == 1 for vv in vals]
                    entry["hit_pixels"] = sum(1 for hh, o in zip(hit, ok) if hh and o)
                    entry["hit_values_other_than_0_1"] = sum(1 for vv, o in zip(vals, ok) if o and vv not in (0, 1))
                    continue
                th = sum(vv for vv, hh, o in zip(vals, hit, ok) if o and hh)
                tm = sum(vv for vv, hh, o in zip(vals, hit, ok) if o and not hh)
                entry["counters"]["%s%s" % (NAMES[k % 10], "_rtoff" if k >= 100 else "_notree" if k >= 10 else "")] = {
                    "total": th + tm, "hit_total": th, "miss_total": tm, "max": max(vv for vv, o in zip(vals, ok) if o),
                    "mean_per_pixel": (th + tm) / float(sum(ok))}
            set_tree_off(False)
            set_diag(0)
            results["scenes"][key] = entry
            note("%s done" % key)
except Exception:
    results["error"] = traceback.format_exc()
results["log"] = log
with open(os.path.join(OUT, "results.json"), "w") as f:
    json.dump(results, f, indent=2)
if os.environ.get("FREPPUCCINO_BENCH_EXIT") == "1":
    set_diag(0)
    doc.Modified = False
    Rhino.RhinoApp.RunScript("_-Exit", False)
