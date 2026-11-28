# Plant Draw for Revit

A Plant 3D style **3D Pipe & Duct Direction Pad** for Autodesk Revit 2025 / 2026. Route real
**pipes**, **ducts** (rectangular, round, and oval), or **3D model lines** directly in your
orthographic 3D view: snap onto an existing nozzle/pipe/duct, pick a compass bearing (`N`, `NE`,
`E`, `SE`, `S`, `SW`, `W`, `NW`, `Up`, `Down`) or lock onto world **X / Y / Z**, type a distance,
and press **Enter** — complete with automatic **elbows**, **transitions**, **unions**, and
**branch tees/taps**.

```
Plant Draw  ->  3D Direction Pad  /  Snap Connector
```

## Why

AutoCAD Plant 3D lets you route in 3D with a compass and ortho locks: snap to a nozzle, pick a
direction, type a distance, and keep going while elbows drop in automatically. Revit's native 3D
view lacks that compass-driven routing loop. **Plant Draw** adds it on top of Revit MEP.

## What you get

| Feature | Detail |
| --- | --- |
| **Pipe routing** | Pick **Piping System Type**, **Pipe Type**, and **Nominal Diameter** (loaded from the Pipe Type's `RoutingPreferenceManager`, or type any size) |
| **Duct routing** | Pick **Mechanical System Type**, **Duct Type** (`[Rect]`, `[Round]`, `[Oval]`), and **Width × Height** (with one-click **Swap W/H**) or **Diameter** |
| **3D Model lines** | Sketch layout centerlines or clearance grids on automatic 3D work planes |
| **Auto-fittings** | Automatically inserts **elbows** on turns (including vertical rectangular duct riser cross-section alignment), **transitions/reducers** on size changes, **unions**, and **branch tees / takeoffs** |
| **Connector snapping** | Click **Snap MEP connector** to snap onto any open Pipe, Duct, Fitting, Valve, Air Terminal, or Equipment port — or click mid-run on an existing Pipe/Duct to branch off with a Tee/Tap — and auto-adopt its system, type, and size |
| **Compass ring** | 8 clickable sectors (`N`, `NE`, `E`, `SE`, `S`, `SW`, `W`, `NW`) plus `Up +Z` / `Down -Z` and `180°` flip |
| **World axis locks** | `X`, `Y`, `Z` toggles (click gizmo arms, press `X` / `Y` / `Z`, or use the radios) |
| **Ortho & exact angles** | `F8` ortho snap (90° steps), plus exact survey **Bearing** (0–360°) and **Elevation** (−90° … +90°) |
| **Compass frames** | Project north, True north (reads project base point rotation), or Screen-relative |
| **Units & presets** | Millimetres, metres, inches, or feet-and-inches with automatic conversion and quick-distance buttons |
| **Smart Undo** | Removes the last segment *and* its auto-inserted elbow/fitting, restoring the previous segment's trimmed endpoint and anchor |

## Requirements

* Windows (Revit is Windows only).
* Autodesk Revit **2025** or **2026** (both run on .NET 8 — auto-detected by the build/installer).
* .NET 8 SDK — only needed to build (`dotnet --list-sdks`).

## Install

Simply **close Revit** and double-click **`Install-PlantDraw.bat`** in the repository root — or run from PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File .\install\Install-PlantDraw.ps1
```

The installer auto-detects Revit 2026 and/or Revit 2025, builds `PlantDraw.dll`, and installs per-user (no admin rights):

* binaries → `%LOCALAPPDATA%\PlantDraw\bin\PlantDraw.dll`
* manifest → `%APPDATA%\Autodesk\Revit\Addins\<2025|2026>\PlantDraw.addin`

Start Revit and open the **Plant Draw** ribbon tab. Uninstall anytime with `.\install\Uninstall-PlantDraw.ps1`.

Full details: [docs/INSTALL.md](docs/INSTALL.md).

## Quick workflow

1. Open an **orthographic 3D view** (*Default 3D View*, with Projection = *Orthographic*).
2. Ribbon → **Plant Draw → 3D Direction Pad**.
3. Click **Snap MEP connector** (to continue or branch from an existing pipe, duct, or equipment nozzle) or **Pick start point**.
4. Choose **Pipe** or **Duct**, verify your **System**, **Type**, and **Size**, pick a compass direction (`N`, `E`, `S`, `W`, `U`, `D`), type the distance, and press **Enter**.
5. Keep chaining: `N 3000` → `Up 1500` → `E 2000` builds the 3D run and inserts elbows at each turn automatically.

### Keyboard shortcuts

| Key | Action |
| --- | --- |
| `N` `E` `S` `W` | Compass bearing |
| `U` / `D` | Straight up (`+Z`) / straight down (`-Z`) |
| `X` `Y` `Z` | Toggle world axis lock |
| `F8` | Toggle ortho (90° snap) |
| `Enter` | Draw segment (and auto-connect fitting) |

Full walkthrough and recipes: [docs/USAGE.md](docs/USAGE.md).

## Try the interactive preview without Revit

`preview/plant-draw-preview.html` is a standalone browser preview of the 3D Pipe & Duct Direction Pad — complete with the compass, Pipe/Duct spec controls, sample Pump & AHU connectors to snap onto, auto-elbows, and an orbitable 3D viewport.

Verify its routing and direction maths in Node:

```bash
node preview/tests/check-preview.mjs
```
