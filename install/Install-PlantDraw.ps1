<#
.SYNOPSIS
    Builds and installs the Plant Draw add-in for Autodesk Revit 2025 / 2026.

.DESCRIPTION
    Per-user install. Nothing is written outside %LOCALAPPDATA% and
    %APPDATA%\Autodesk\Revit\Addins, so no administrator rights are needed.

    Auto-detects Revit 2026 and/or Revit 2025 (including custom install paths
    when registered in Windows) and clears Windows Mark-of-the-Web flags from
    downloaded ZIP archives automatically.

    The DLL is installed to: %LOCALAPPDATA%\PlantDraw\bin\PlantDraw.dll
    The manifest is installed to: %APPDATA%\Autodesk\Revit\Addins\<version>\PlantDraw.addin

.EXAMPLE
    .\Install-PlantDraw.ps1

.EXAMPLE
    .\Install-PlantDraw.ps1 -RevitVersion 2025 -Configuration Debug

.EXAMPLE
    .\Install-PlantDraw.ps1 -RevitApiDir "D:\Apps\Autodesk\Revit 2026\"
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$RevitVersion = '',

    [string]$RevitApiDir = '',

    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'

function Write-Step {
    param([string]$Message)
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Find-RevitApiFolder {
    param([string]$Version)

    $candidates = @(
        "C:\Program Files\Autodesk\Revit $Version",
        "D:\Program Files\Autodesk\Revit $Version",
        "D:\Autodesk\Revit $Version"
    )

    try {
        $regRoot = "HKLM:\SOFTWARE\Autodesk\Revit\$Version"
        if (Test-Path -LiteralPath $regRoot) {
            foreach ($subKey in Get-ChildItem -LiteralPath $regRoot -ErrorAction SilentlyContinue) {
                $props = Get-ItemProperty -LiteralPath $subKey.PSPath -ErrorAction SilentlyContinue
                if ($props -and $props.InstallLocation) {
                    $candidates += $props.InstallLocation.TrimEnd('\')
                }
            }
        }
    }
    catch {
        # Ignore registry lookup issues on locked-down machines.
    }

    foreach ($dir in $candidates) {
        if ($dir -and (Test-Path -LiteralPath (Join-Path $dir 'RevitAPI.dll'))) {
            return $dir
        }
    }

    return $null
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot 'src\PlantDraw\PlantDraw.csproj'
$manifestTemplate = Join-Path $PSScriptRoot 'PlantDraw.addin'

if (-not (Test-Path -LiteralPath $projectPath)) {
    throw "Cannot find the project at $projectPath. Run this script from the repository's install folder."
}

# -- 0. clear Mark-of-the-Web if extracted from a downloaded ZIP --------------
try {
    Get-ChildItem -LiteralPath $repoRoot -Recurse -File -ErrorAction SilentlyContinue |
        Unblock-File -ErrorAction SilentlyContinue
}
catch {
    # Non-fatal if filesystem does not use NTFS alternate data streams.
}

# -- 1. detect installed Revit 2025 / 2026 ------------------------------------
$detectedDirs = @{}
$targetVersions = @()

if ($RevitVersion) {
    $targetVersions = @($RevitVersion)
    if ($RevitApiDir) {
        $detectedDirs[$RevitVersion] = $RevitApiDir.TrimEnd('\')
    }
    else {
        $found = Find-RevitApiFolder -Version $RevitVersion
        if ($found) {
            $detectedDirs[$RevitVersion] = $found
        }
    }
}
else {
    foreach ($ver in @('2026', '2025')) {
        $found = Find-RevitApiFolder -Version $ver
        if ($found) {
            $targetVersions += $ver
            $detectedDirs[$ver] = $found
        }
    }

    if ($targetVersions.Count -eq 0) {
        $targetVersions = @('2026')
        if ($RevitApiDir) {
            $detectedDirs['2026'] = $RevitApiDir.TrimEnd('\')
        }
    }
}

$buildVersion = $targetVersions[0]
$effectiveApiDir = if ($RevitApiDir) { $RevitApiDir } elseif ($detectedDirs.ContainsKey($buildVersion)) { $detectedDirs[$buildVersion] + '\' } else { '' }

# -- 2. build -----------------------------------------------------------------
if (-not $SkipBuild) {
    Write-Step "Building Plant Draw ($Configuration, Revit $buildVersion API)"

    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $dotnet) {
        throw 'The .NET 8 SDK (or newer) was not found. Install .NET 8 SDK (x64) from https://dotnet.microsoft.com/download/dotnet/8.0 and run this installer again.'
    }

    $buildArgs = @(
        'build', $projectPath,
        '-c', $Configuration,
        '-p:Platform=x64',
        "-p:RevitVersion=$buildVersion",
        '--nologo'
    )

    if ($effectiveApiDir) {
        $buildArgs += "-p:RevitApiDir=$effectiveApiDir"
    }

    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "The build failed (exit code $LASTEXITCODE). If Revit is installed in a custom folder, run: .\install\Install-PlantDraw.ps1 -RevitApiDir `"D:\Path\To\Revit 2026\`""
    }
}

# -- 3. locate the built assembly ---------------------------------------------
$candidates = @(
    (Join-Path $repoRoot "src\PlantDraw\bin\$Configuration\PlantDraw.dll"),
    (Join-Path $repoRoot "src\PlantDraw\bin\$Configuration\net8.0-windows\PlantDraw.dll"),
    (Join-Path $repoRoot "src\PlantDraw\bin\x64\$Configuration\net8.0-windows\PlantDraw.dll")
)

$dllPath = $null
foreach ($candidate in $candidates) {
    if (Test-Path -LiteralPath $candidate) {
        $dllPath = $candidate
        break
    }
}

if (-not $dllPath) {
    throw "PlantDraw.dll was not found after the build. Checked: $($candidates -join '; ')"
}

# -- 4. copy the payload ------------------------------------------------------
$installRoot = Join-Path $env:LOCALAPPDATA 'PlantDraw'
$binDir = Join-Path $installRoot 'bin'

Write-Step "Installing binaries to $binDir"
New-Item -ItemType Directory -Force -Path $binDir | Out-Null

$targetDll = Join-Path $binDir 'PlantDraw.dll'

# Revit locks loaded assemblies; if it is running, tell the user clearly.
try {
    Copy-Item -LiteralPath $dllPath -Destination $targetDll -Force
    Unblock-File -LiteralPath $targetDll -ErrorAction SilentlyContinue
}
catch {
    throw "Could not overwrite $targetDll because Revit is currently using it. Close Autodesk Revit completely and run this installer again."
}

$pdbSource = [System.IO.Path]::ChangeExtension($dllPath, '.pdb')
if (Test-Path -LiteralPath $pdbSource) {
    $targetPdb = Join-Path $binDir 'PlantDraw.pdb'
    Copy-Item -LiteralPath $pdbSource -Destination $targetPdb -Force
    Unblock-File -LiteralPath $targetPdb -ErrorAction SilentlyContinue
}

# -- 5. write the manifest(s) -------------------------------------------------
$assemblyXml = [System.Security.SecurityElement]::Escape($targetDll)
$manifestRaw = Get-Content -LiteralPath $manifestTemplate -Raw
$manifest = $manifestRaw.Replace('__ASSEMBLY__', $assemblyXml)
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

foreach ($ver in $targetVersions) {
    $addInDir = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$ver"
    New-Item -ItemType Directory -Force -Path $addInDir | Out-Null
    $addInPath = Join-Path $addInDir 'PlantDraw.addin'
    [System.IO.File]::WriteAllText($addInPath, $manifest, $utf8NoBom)
    Unblock-File -LiteralPath $addInPath -ErrorAction SilentlyContinue
    Write-Step "Manifest written to $addInPath"
}

Write-Host ''
Write-Host "Plant Draw v2.0 installed for Revit $($targetVersions -join ', ')." -ForegroundColor Green
Write-Host 'Next steps:'
Write-Host '  1. Start Revit (if prompted about an Unsigned Add-In, click "Always Load").'
Write-Host '  2. Open your Mechanical / Company HVAC project and open a {3D} view.'
Write-Host '  3. Click the "Plant Draw" ribbon tab -> "3D Direction Pad".'
Write-Host ''
Write-Host 'Uninstall anytime with: .\install\Uninstall-PlantDraw.ps1'
