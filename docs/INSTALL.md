# Installing Plant Draw (Revit 2025 / 2026)

Plant Draw installs **per-user** into `%LOCALAPPDATA%\PlantDraw` and `%APPDATA%\Autodesk\Revit\Addins\<version>\`—so **no Administrator rights** are needed (even on locked-down company workstations).

## 1. Prerequisites

| Requirement | Notes |
| --- | --- |
| **Autodesk Revit 2025 or 2026** (Windows x64) | Close Revit before installing or updating so `PlantDraw.dll` is not locked. |
| **.NET 8 SDK (x64)** (or newer, e.g. .NET 9 / 10 SDK) | Needed once to compile `PlantDraw.dll`: https://dotnet.microsoft.com/download/dotnet/8.0 |

To check if the .NET SDK is already on your PC, open PowerShell or Command Prompt and run:

```powershell
dotnet --list-sdks
```

If you see `8.0.x` (or newer), you are ready to go.

---

## 2. Easiest Install (Double-Click `Install-PlantDraw.bat`)

1. **Close Revit** if it is open.
2. In Windows File Explorer, open the repository folder and double-click **`Install-PlantDraw.bat`**.

Or run from PowerShell in the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File .\install\Install-PlantDraw.ps1
```

### What the installer does automatically
1. Clears Windows *Mark-of-the-Web* (`Unblock-File`) if you downloaded the repository as a `.zip` file.
2. Auto-detects **Revit 2026** and/or **Revit 2025** (including non-default drive paths registered in Windows).
3. Builds `PlantDraw.dll` (`Release | x64`, `net8.0-windows`).
4. Copies `PlantDraw.dll` to `%LOCALAPPDATA%\PlantDraw\bin\`.
5. Writes `PlantDraw.addin` into `%APPDATA%\Autodesk\Revit\Addins\2026\` (and/or `2025\`).

### First Launch in Revit
1. Start **Revit 2026** (or **2025**).
2. Revit will show a one-time **Security – Unsigned Add-In** dialog for `PlantDraw.dll` — click **Always Load**.
3. Open your Mechanical or Company HVAC template, switch to an orthographic **`{3D}`** view, and open the **Plant Draw** ribbon tab → **3D Direction Pad**.

---

## 3. Useful Installer Options

```powershell
# Target Revit 2025 specifically
powershell -ExecutionPolicy Bypass -File .\install\Install-PlantDraw.ps1 -RevitVersion 2025

# Custom Revit installation folder (e.g. D:\ drive)
powershell -ExecutionPolicy Bypass -File .\install\Install-PlantDraw.ps1 -RevitApiDir "D:\Autodesk\Revit 2026\"

# Install an already-compiled build without running dotnet build
powershell -ExecutionPolicy Bypass -File .\install\Install-PlantDraw.ps1 -SkipBuild
```

---

## 4. Building Without Installing (Visual Studio or CLI)

```powershell
.\build.ps1
```

Output: `src\PlantDraw\bin\Release\PlantDraw.dll`.

In **Visual Studio 2022+**: open `PlantDraw.sln`, choose **`Release | x64`**, and click **Build Solution**. If Revit is installed in a custom directory, create `src\PlantDraw\PlantDraw.user.props`:

```xml
<Project>
  <PropertyGroup>
    <RevitApiDir>D:\Autodesk\Revit 2026\</RevitApiDir>
  </PropertyGroup>
</Project>
```

---

## 5. Updating or Uninstalling

* **Update**: Close Revit, pull/download the latest folder, and double-click **`Install-PlantDraw.bat`** again. Your saved settings in `%APPDATA%\PlantDraw\settings.json` are preserved.
* **Uninstall**:
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\install\Uninstall-PlantDraw.ps1
  ```
