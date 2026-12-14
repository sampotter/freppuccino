#! python3
import json
import os
import traceback

import System
import Rhino
import Rhino.Geometry as rg

HERE = os.path.dirname(os.path.abspath(__file__))
LABEL = os.environ.get("FREPPUCCINO_FIT_LABEL", "sweep")
OUT = os.path.join(HERE, "native", LABEL)
os.makedirs(OUT, exist_ok=True)
doc = Rhino.RhinoDoc.ActiveDoc
TOL = 2e-5


def clear():
    for o in list(doc.Objects.GetObjectList(Rhino.DocObjects.ObjectEnumeratorSettings())):
        doc.Objects.Delete(o.Id, True)


def periodic(pts):
    return rg.NurbsCurve.Create(True, 3, [rg.Point3d(x, y, 0) for x, y in pts])


def extrude(curves):
    clear()
    doc.ModelAbsoluteTolerance = TOL
    doc.Objects.UnselectAll()
    for c in curves:
        doc.Objects.Select(doc.Objects.AddCurve(c))
    before = set(o.Id for o in doc.Objects)
    Rhino.RhinoApp.ClearCommandHistoryWindow()
    ok = Rhino.RhinoApp.RunScript("_FExtrude 1", False)
    hist = [l for l in (Rhino.RhinoApp.CommandHistoryWindowText or "").splitlines() if "FExtrude" in l]
    created = len([o for o in doc.Objects if o.Id not in before])
    return ok, created, hist


results = {"tolerance": TOL, "cases": []}
try:
    profiles = json.load(open(os.path.join(HERE, "..", "bvh", "native", "profiles.json")))
    for name in ["blob12", "blob40"]:
        outer = periodic(profiles[name][0])
        dom = outer.Domain
        for k in range(32):
            t = dom.ParameterAt((k + 0.5) / 32)
            p = outer.PointAt(t)
            tan = outer.TangentAt(t)
            n = rg.Vector3d(-tan.Y, tan.X, 0)
            if outer.Contains(p + n * 1e-3, rg.Plane.WorldXY, 1e-9) != Rhino.Geometry.PointContainment.Inside:
                n = -n
            curv = outer.CurvatureAt(t) * n
            r = 0.05
            for g in [0.6, 0.7, 0.8, 0.9, 1.0, 1.1, 1.25]:
                centre = p + n * (r + g * TOL)
                hole = rg.ArcCurve(rg.Circle(rg.Point3d(centre.X, centre.Y, 0), r))
                ok, created, hist = extrude([outer.DuplicateCurve(), hole])
                results["cases"].append({"profile": name, "k": k, "gap": g, "curvature_toward_inside": curv, "created": created, "history": hist})
except Exception:
    results["error"] = traceback.format_exc()
with open(os.path.join(OUT, "results.json"), "w") as f:
    json.dump(results, f, indent=1)
if os.environ.get("FREPPUCCINO_FIT_EXIT") == "1":
    doc.Modified = False
    Rhino.RhinoApp.RunScript("_-Exit", False)
