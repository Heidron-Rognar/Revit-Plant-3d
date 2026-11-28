# Using the 3D Pipe & Duct Direction Pad

## Before you draw

* Use an **orthographic 3D view** (`View Properties → Projection Mode = Orthographic`, or Revit's *Default 3D View*). Perspective views cannot host model geometry.
* For **Pipes** and **Ducts**, use a project/template that has MEP pipe/duct types, systems, and elbow/tee families loaded (for example Revit's *Systems / Mechanical / Plumbing* templates).
* The pad is **modeless** — leave it open while you orbit, zoom, select equipment, and route.

## The Plant 3D routing loop

1. **Where am I starting?**
   * Click **Snap MEP connector** and click any existing Pipe, Duct, Fitting, Valve, Air Terminal, or Equipment port (click near an open end to continue, or click mid-run on a pipe/duct to branch off with a Tee/Takeoff!).
   * Or click **Pick start point** to start anywhere in 3D space (if you click an open MEP connector, it still snaps automatically).
   * Or select an element in Revit and click **Start from selection**.
2. **What am I routing?**
   * Pick **Pipe**, **Duct**, or **Model line**.
   * When *Match system, type & size when snapping to existing MEP* is checked, snapping onto an existing pipe, duct, or equipment port automatically configures the mode, system, type, and dimensions for you.
3. **Which way and how far?**
   * Click a compass sector (`N`, `NE`, `E`, `SE`, `S`, `SW`, `W`, `NW`), `Up +Z` / `Down -Z`, or lock onto world `X` / `Y` / `Z`.
   * Type the distance and press **Enter**.

With **Chain** and **Auto-insert elbows, transitions & branch tees/taps** turned on, each new segment starts where the previous one ended and automatically places the appropriate Revit fitting.

---

## Pipe routing

When **Draw as: Pipe** is selected:

* **System** — lists every `PipingSystemType` in the active model (*Hydronic Supply*, *Domestic Cold Water*, *Sanitary*, etc.).
* **Pipe type** — lists every `PipeType` in the model.
* **Diameter** — populated with nominal diameters from the selected `PipeType`'s `RoutingPreferenceManager` (in your active display unit), or type any custom diameter (e.g. `80`, `100 mm`, `4"`).

## Duct routing

When **Draw as: Duct** is selected:

* **System** — lists every `MechanicalSystemType` (*Supply Air*, *Return Air*, *Exhaust Air*, etc.).
* **Duct type** — lists every `DuctType` tagged with its profile shape (`[Rect]`, `[Round]`, or `[Oval]`).
* **Dimensions**:
  * **Round ducts** show a **Diameter** box populated from `Manage → MEP Settings → Mechanical Settings → Duct Settings → Round`.
  * **Rectangular & Oval ducts** show **Width × Height** boxes plus a one-click **Swap W/H** button.
* **Vertical risers**: When turning straight up or down (`±Z`) from a rectangular/oval duct, Plant Draw automatically rotates the vertical duct around its centerline so its Width and Height axes align with the horizontal run before inserting the 90° elbow.

Click **Refresh types** anytime if you load new Pipe/Duct families while the pad is open.

---

## Automatic fittings & connector snapping

When **Auto-insert elbows, transitions & branch tees/taps** is enabled:

| Situation | Fitting placed |
| --- | --- |
| Turn between chained segments (e.g. 90° or 45°) | `NewElbowFitting` |
| Straight continuation with a size change | `NewTransitionFitting` (reducer / transition) |
| Straight continuation at the same size | `NewUnionFitting` (or direct connector hookup on equipment nozzles) |
| Snapped to the middle of an existing Pipe or Duct | `NewTeeFitting` (splits the trunk with `BreakCurve`) or `NewTakeoffFitting` according to the type's *Preferred Junction Type* |

Each segment + fitting pair is wrapped in a `TransactionGroup` so a single **Ctrl+Z** (or **Undo last** in the pad) cleanly removes both the segment and its fitting, and restores the previous pipe/duct's trimmed endpoint back to the corner point so you can immediately route in another direction. If a project lacks a fitting family for a particular bend, the pipe/duct segment is still kept and the status bar explains why the fitting was skipped.

---

## Compass, axis locks, ortho & exact angles

* **Compass frame**:
  * *Project north* — `+Y` is North, `+X` is East.
  * *True north* — rotated by the project base point angle (`Manage → Project Location`).
  * *Screen* — up on screen in the active 3D view is North.
* **Axis lock (`X`, `Y`, `Z`)** — hard-locks the run to a world axis; press **180** to flip `+` / `-`.
* **Ortho (`F8`)** — snaps bearings to 90° steps and elevations to `0°` / `±90°`.
* **Bearing & Elevation** — enter exact survey bearing (`0–360°`, clockwise from North) and slope/elevation angle (`-90° … +90°`), then click **Set**.

## Accepted distance & size formats

| Input | Meaning |
| --- | --- |
| `2400` | 2400 in current display units |
| `2400 mm` | 2400 millimetres |
| `2.4 m` | 2.4 metres |
| `96 in` | 96 inches |
| `8'` / `8'-6"` / `8 ft 6 in` | Feet and inches |
