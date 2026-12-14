#! python3
import json
import os
import traceback

import System
import Rhino
import Rhino.Geometry as rg

HERE = os.path.dirname(os.path.abspath(__file__))
LABEL = os.environ.get("FREPPUCCINO_FIT_LABEL", "neck")
OUT = os.path.join(HERE, "native", LABEL)
os.makedirs(OUT, exist_ok=True)
doc = Rhino.RhinoDoc.ActiveDoc
TOL = 2e-5


def clear():
    for o in list(doc.Objects.GetObjectList(Rhino.DocObjects.ObjectEnumeratorSettings())):
        doc.Objects.Delete(o.Id, True)


def dumbbell(width, shift):
    a = (1.5 * width - 2) / 4
    top = [(2.5, 0), (2.2, 1), (1.5, 1.3), (0.8, 1), (0, a), (-0.8, 1), (-1.5, 1.3), (-2.2, 1), (-2.5, 0)]
    pts = top + [(x, -y) for x, y in reversed(top[1:-1])]
    pts = [(x + (shift if abs(x) == 0.8 else 0), y) for x, y in pts]
    return rg.NurbsCurve.Create(True, 3, [rg.Point3d(x, y, 0) for x, y in pts])


def extrude(curve):
    clear()
    doc.ModelAbsoluteTolerance = TOL
    doc.Objects.UnselectAll()
    doc.Objects.Select(doc.Objects.AddCurve(curve))
    before = set(o.Id for o in doc.Objects)
    Rhino.RhinoApp.ClearCommandHistoryWindow()
    Rhino.RhinoApp.RunScript("_FExtrude 1", False)
    hist = [l for l in (Rhino.RhinoApp.CommandHistoryWindowText or "").splitlines() if "FExtrude" in l]
    return len([o for o in doc.Objects if o.Id not in before]), hist


results = {"tolerance": TOL, "cases": []}
try:
    for shift in [0.0, 0.013, 0.031, 0.057]:
        for g in [0.05, 0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.8, 1.2]:
            c = dumbbell(g * TOL, shift)
            ok, top = c.ClosestPoint(rg.Point3d(0, 1, 0))
            ok2, bottom = c.ClosestPoint(rg.Point3d(0, -1, 0))
            width = c.PointAt(top).DistanceTo(c.PointAt(bottom))
            created, hist = extrude(c)
            results["cases"].append({"shift": shift, "gap": g, "measured_width_over_tol": width / TOL, "created": created, "history": hist})
except Exception:
    results["error"] = traceback.format_exc()
with open(os.path.join(OUT, "results.json"), "w") as f:
    json.dump(results, f, indent=1)
if os.environ.get("FREPPUCCINO_FIT_EXIT") == "1":
    doc.Modified = False
    Rhino.RhinoApp.RunScript("_-Exit", False)
