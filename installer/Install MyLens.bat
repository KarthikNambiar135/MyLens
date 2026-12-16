@echo off
setlocal
title MyLens Installer
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-MyLens.ps1"
if errorlevel 1 (
    echo.
    echo Installation hit an issue. Press any key to close...
    pause >nul
)
