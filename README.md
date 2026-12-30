<p align="center">
  <img src="art/logo.svg" alt="Freppuccino icon" width="80">
</p>

# Freppuccino

Freppuccino makes implicit geometry available natively in Rhino for everyone.

---

# What is implicit geometry?

Implicit geometry is a geometry type that is made parametrically using functions (don't worry, you don't need to know the functions!).

---

# How do I get it?

1. Check the latest releases on this project
1. Download the latest yak
1. Drag and drop the yak onto your Rhino

**OR**

1. Download the yak from the package manager inside Rhino by running the `PackageManager` command

---

# How do I use it?

1. Run the `Freppuccino` command to open the side panel and switch to the Freppuccino toolbar.
1. If the panel shows "This view isn't showing F-reps" at the top, click **F-rep display mode** to switch the active viewport to the Freppuccino display mode
1. Use the buttons on the panel to create simple geometry types like a box or a sphere
1. Select 2+ F-reps and choose a blend style – Union, subtract or intersect.
1. Click "Apply Union"
1. Modify the blend radius
1. You're done! Move and rotate objects as you would normally in Rhino.
1. Run `FrepMesh` to mesh selected F-reps. To bake an individual extrusion, right-click it in the tree and choose `Mesh` for the usual meshing options, `Curve` for its profile curves, or `Brep` for a capped solid at the current height. The F-rep stays editable.

### Editing an extrusion

Select an extrusion in the tree. **Height** shows its full length along the extrusion axis. Choose **Forward** to keep the start cap fixed, **Both** to keep the center fixed, or **Reverse** to keep the end cap fixed. Changing direction alone leaves the model in place.

One-sided extrusions start in Forward, including those created with a negative distance. Extrusions made with `BothSides` start in Both. Each extrusion remembers its setting. Older models without a stored creation mode default to Both.

The **Curve** bake uses the fixed plane for the current direction. **Forward** uses the start cap, **Both** uses the center and **Reverse** uses the end cap. When creating an extrusion, you can change options at the height prompt even with preselected curves. `DeleteInput` defaults to `No` each time.

### Converting Rhino geometry

Select Breps, extrusions, surfaces or meshes and run `ToFRep` from the command line or toolbar. Closed solids convert in place. Meshes use their own faces.

If any inputs are open, enter a single **thickness** in model units. Positive values extend along the surface or mesh normals. Negative values go the other way. For example, entering `2` adds a wall 2 units thick on one side. Closed objects in the same selection keep their geometry. Cancel the prompt to leave the whole selection unchanged.

The command replaces each successful open input with its thickened solid and retains the object ID, layer and name. Undo restores the original selection's geometry. Inputs that cannot form a closed, consistently oriented manifold are skipped. If an offset fails, try a smaller thickness or reverse its direction.

Freppuccino saves a snapshot of the converted solid and rebuilds its distance field when the file opens. Use the gumball to move, rotate or scale the result. Direct edits to the source faces do not update the snapshot.

Snapshots can increase file size and reopening time. If a field cannot load or fit in the viewport texture, Freppuccino warns you and leaves out the entire affected blend to avoid baking it with missing parts. For a full texture, hide unrelated solids and try again.

The viewport samples an adaptive grid. Its finest cells can reach 1/1024 of the longest side, with less detail when the field reaches its memory limit. Very thin walls and tight gaps can disappear, sharp edges can soften, and large offsets can differ from the bake. Picking and `FrepMesh` use distances to the underlying triangles. Choose a fine enough mesh resolution for the features you need.

## Fillets

Run `FFillet` from the toolbar or **Fillet edges** in the panel. Preselect a shape or a nested component to narrow the guides. Click an edge, Shift-click to add, Ctrl-click to remove, or drag a window from left to right. Drag the other way to include crossing edges. Double-click for a tangent chain. Use **Parallel** or **FaceEdges** on a box, or **Top**, **Bottom** and **Vertical** on an extrusion.

Drag the orange radius handle or enter a radius in model units. **ByRegion** limits the effect to a sphere or box. Drag the teal center in the view plane, then fine-tune the center, size and falloff in the panel. Enter commits the preview and Esc cancels. Select a fillet in the tree to edit it with `FEditFillet`, use the eye to bypass it, or choose **Remove fillet** to keep the underlying shape.

For a Boolean join, select a row in a group and choose **ByObjects**. This rounds its join with the preceding result. Selecting a whole group targets eligible joins. Selecting separate top-level shapes and using **ByObjects** creates a union. A simple two-primitive group with one closed intersection can also show a purple seam guide. A join applies to the entire relationship. Use a region to limit its extent.

Box edges, cylinder and cone rims, and full extrusion perimeters use circular sections. The requested radius is local to the shape and can be limited by its size. Nonuniform scaling stretches a round. Boolean joins are most accurate at right angles. Nearby surfaces can blend across small gaps. Converted geometry, individual profile spans and sampled FFunction creases use local approximations. Check the result after topology changes, at crowded corners, and when the radius approaches the wall thickness. Pick a `FrepMesh` resolution fine enough to resolve the radius.

## Commands

| Command | What it does |
|---|---|
| `Freppuccino` | Opens the side panel and activates the Freppuccino toolbar |
| `FBox` `FSphere` `FCylinder` `FCone` `FPyramid` `FEllipsoid` `FTorus` | Creates an F-rep primitive |
| `FExtrude` | Extrudes closed planar curves into an F-rep prism. Overlapping and nested curves fill even-odd (a curve inside another is a hole); lines and arcs stay exact, free-form curves are converted within the tolerance. Options: `BothSides`, `DeleteInput`, `Tolerance` |
| `ToFRep` | Converts Breps, surfaces, extrusions and meshes to F-reps in place. Prompts for thickness on open inputs |
| `FFunction` | Creates an F-rep from your own SDF code |
| `FFillet` `FEditFillet` | Creates and edits edge or Boolean fillets with optional influence regions |
| `FUnion` `FDifference` `FIntersect` | Combines F-reps, optionally with a smooth blend |
| `FTwist` `FBend` `FRepeat` `FOffset` | Twists, bends, repeats or offsets an F-rep or group |
| `FrepMesh` | Meshes F-reps into a Rhino mesh |
| `FZebra` `FZebraOff` | Zebra stripes on F-rep surfaces |
| `FrepSettings` | Freppuccino settings |

---

# FAQ

| Q/A | Answer |
|---|---|
| Q | I can't see the F-reps! |
| A | Click the "F-rep display mode" button at the top of the panel. It shows whenever the active viewport isn't in the Freppuccino display mode. You can also pick "Freppuccino" from Rhino's display mode menu |
| | |
| Q | I can't seem to connect two geometries? |
| A | The objects MUST be F-reps, regular boxes are not compatible (yet). |
| | |
| Q | The yak does not work for me? |
| A | Freppuccino needs Rhino 9 (Windows or Mac) or Rhino 8.19+ (Windows). Rhino 7 and Rhino 8 for Mac are not supported. |
| | |
| Q | `The duck`? It haunts my nightmares and scares my cat! |
| A | Our research suggests that `The duck` does not exist, and as such, should be ignored. |

---

# BUILD

Freppuccino is very easy to build.
Run `dotnet build` from the root.
To debug, use the `Rhino 9 + Freppuccino` launch profile in VSCode.

## Yak package

Run `powershell -ExecutionPolicy Bypass -File yak/build-yak.ps1` (or the `build yak` VS Code task).
This builds Release for Rhino 9 and Rhino 8, bundles the plugin, side panel UI and native shader libraries, and writes
`artifacts/yak/freppuccino-<version>-rh9_0-any.yak` (Rhino 9, Windows + Mac) and `artifacts/yak/freppuccino-<version>-rh8_19-win.yak` (Rhino 8.19+, Windows).
Push both for a release; Rhino's Package Manager installs the right one. Pass `-Rhino 9` or `-Rhino 8` to build only one.

- Install locally: drag the `.yak` onto Rhino 9, or run `"C:\Program Files\Rhino 9\System\Yak.exe" install artifacts\yak\<file>.yak`
- Options: `-Platform win|mac|any` (default: `any` for Rhino 9, `win` for Rhino 8), `-Version 0.2.0` (default: `<Version>` in Freppuccino.csproj), `-Yak <path to Yak.exe>`
- Private repository: `-Repo \\server\share\rhino-packages` copies the `.yak` into that folder and runs `yak cache`. Add the folder to `Rhino.Options.PackageManager.Sources` (Options → Advanced), separated from `https://yak.rhino3d.com` by `;`.
- Package metadata (authors, description, keywords, icon) lives in `yak/manifest.yml` and `yak/icon.png`.

## CI/CD

`.github/workflows/yak.yml` runs on every push to `main`, every pull request, on `v*` tags, and manually (Actions → Yak → Run workflow).
CI never pushes to the Yak server and needs no secrets.

- Every run: unit tests + both `.yak` builds (Rhino 9 and Rhino 8), uploaded as one workflow artifact (version `<csproj Version>-ci.<run number>`).
- Tag `v1.2.3` (or `v1.2.3-beta.1`): also creates a GitHub Release with both `.yak` files attached.

Releasing: bump `<Version>` in `Freppuccino.csproj`, then `git tag v0.2.0 && git push origin v0.2.0`.
Publishing to the Rhino Package Manager is done by hand: download both `.yak` files from the release,
run `"C:\Program Files\Rhino 9\System\Yak.exe" login`, then `Yak.exe push <file>.yak` for each
(try `--source https://test.yak.rhino3d.com` first).

---

# Authors

- Ben Howes
- Callum Sykes
- Dan Cascaval
- Danniel Cho Valadao
- Luke Gehron
- Mathieu Huard
- Sam Potter
- Sergey Pigach
