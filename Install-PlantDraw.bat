@echo off
setlocal
title Plant Draw v2.0 - Revit 2025 / 2026 Installer
echo ============================================================
echo   Plant Draw v2.0 - Build and Per-User Revit Installer
echo   (No administrator rights required)
echo ============================================================
echo.

powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install\Install-PlantDraw.ps1" %*
set EXIT_CODE=%ERRORLEVEL%

echo.
if not "%EXIT_CODE%"=="0" (
    echo [!] Installation did not complete ^(exit code %EXIT_CODE%^). Check the message above.
) else (
    echo [OK] Done! When you open Revit and see the Security - Unsigned Add-In prompt, click "Always Load".
)
echo.
pause
exit /b %EXIT_CODE%
