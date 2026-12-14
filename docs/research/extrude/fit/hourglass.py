#! python3
import json
import os
import traceback

import System
import Rhino
import Rhino.Geometry as rg

HERE = os.path.dirname(os.path.abspath(__file__))
LABEL = os.environ.get("FREPPUCCINO_FIT_LABEL", "hourglass")
OUT = os.path.join(HERE, "native", LABEL)
os.makedirs(OUT, exist_ok=True)
doc = Rhino.RhinoDoc.ActiveDoc
TOL = 2e-5
P = (0.11100758451860082, 0.7454321057322515)
N = (0.08231906281412411, 0.9966060264203724)
C = [(-1, 0), (-0.9, 1), (0.9, 1), (1, 0)]


def clear():
    for o in list(doc.Objects.GetObjectList(Rhino.DocObjects.ObjectEnumeratorSettings())):
        doc.Objects.Delete(o.Id, True)


def mirror(q, gap):
    d = (q[0] - P[0]) * N[0] + (q[1] - P[1]) * N[1]
    s = gap - 2 * d
    return (q[0] + s * N[0], q[1] + s * N[1])


def hourglass(gap):
    m = [mirror(q, gap) for q in C]
    a = rg.BezierCurve([rg.Point3d(x, y, 0) for x, y in C]).ToNurbsCurve()
    b = rg.BezierCurve([rg.Point3d(x, y, 0) for x, y in m]).ToNurbsCurve()
    b.Reverse()
    pc = rg.PolyCurve()
    pc.Append(a)
    pc.Append(rg.LineCurve(a.PointAtEnd, b.PointAtStart))
    pc.Append(b)
    pc.Append(rg.LineCurve(b.PointAtEnd, a.PointAtStart))
    return pc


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
    for gap in [7.943654416024204e-6, 6e-6, 7e-6, 8.5e-6, 9.5e-6, 1.05e-5]:
        created, hist = extrude(hourglass(gap))
        results["cases"].append({"gap": gap, "gap_over_tol": gap / TOL, "created": created, "history": hist})
except Exception:
    results["error"] = traceback.format_exc()
with open(os.path.join(OUT, "results.json"), "w") as f:
    json.dump(results, f, indent=1)
if os.environ.get("FREPPUCCINO_FIT_EXIT") == "1":
    doc.Modified = False
    Rhino.RhinoApp.RunScript("_-Exit", False)
