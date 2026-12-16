@echo off
setlocal
title MyLens Uninstaller
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Uninstall-MyLens.ps1"
if errorlevel 1 (
    echo.
    echo Uninstall hit an issue. Press any key to close...
    pause >nul
)
