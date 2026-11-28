# Troubleshooting

## The build fails

### `RevitAPI.dll was not found`

`PlantDraw.csproj` and `Install-PlantDraw.ps1` automatically look for Revit 2026 (`C:\Program Files\Autodesk\Revit 2026\`) and then Revit 2025 (`C:\Program Files\Autodesk\Revit 2025\`). If Revit is installed on another drive or folder:

```powershell
.\install\Install-PlantDraw.ps1 -RevitApiDir "D:\Apps\Autodesk\Revit 2026\"
```

Or save it once in `src\PlantDraw\PlantDraw.user.props`:

```xml
<Project>
  <PropertyGroup>
    <RevitApiDir>D:\Apps\Autodesk\Revit 2026\</RevitApiDir>
  </PropertyGroup>
</Project>
```

### `The current .NET SDK does not support targeting .NET 8.0`

Install the **.NET 8 SDK** (`https://dotnet.microsoft.com/download/dotnet/8.0`). Revit 2025 and 2026 run on .NET 8.

## The add-in does not load in Revit

1. **Year folder**: Check `%APPDATA%\Autodesk\Revit\Addins\2026\PlantDraw.addin` (or `...\2025\PlantDraw.addin`).
2. **Blocked DLL**: If downloaded as a ZIP from a browser, run:
   ```powershell
   Get-ChildItem $env:LOCALAPPDATA\PlantDraw -Recurse | Unblock-File
   ```
3. **Revit was open during install**: Close Revit and re-run `.\install\Install-PlantDraw.ps1`.

## Pipe or Duct mode says "This project has no pipe/duct type" or skips elbows

* Architectural-only templates sometimes have no `PipeType`, `DuctType`, or elbow/tee fitting families configured in **Routing Preferences**.
* Open a **Systems / Mechanical / Plumbing** template, or use *Insert → Load Autodesk Family* to load Pipe/Duct Elbow and Tee fittings, then assign them under *Type Properties → Edit → Routing Preferences*, and click **Refresh types** in the pad.
* When an elbow cannot be inserted (for instance, no elbow family is configured in Routing Preferences or the segment is shorter than the fitting engagement length), Plant Draw keeps the pipe/duct segment and explains why in the bottom status bar (`[fitting skipped: ...]`).

## Perspective 3D view warning

Revit refuses model creation and point picking in perspective cameras. Select the 3D view and set **Projection Mode = Orthographic** in the Properties palette (or open Revit's *Default 3D View*).

## Resetting preferences

Delete `%APPDATA%\PlantDraw\settings.json` to reset units, sizes, toggles, and window position back to defaults.
