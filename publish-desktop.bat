@echo off
title cyberFlow Launcher - Publish
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File ".\scripts\publish-desktop.ps1"
if errorlevel 1 (
    echo.
    echo FEHLER beim Publish. .NET 8 SDK installiert?
    pause
    exit /b 1
)
echo.
pause
