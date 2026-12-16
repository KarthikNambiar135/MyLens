param(
    [switch]$PurgeUserData
)

$ErrorActionPreference = "SilentlyContinue"

$AppName = "MyLens"
$InstallRoot = Join-Path $env:LOCALAPPDATA "MyLens"
$AppDir = Join-Path $InstallRoot "app"
$RunKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"

Write-Host ""
Write-Host "=========================================" -ForegroundColor Yellow
Write-Host "          MyLens Uninstaller             " -ForegroundColor Yellow
Write-Host "=========================================" -ForegroundColor Yellow
Write-Host ""

# 1. Stop running process
Get-Process -Name "MyLens" | Stop-Process -Force
Start-Sleep -Milliseconds 700

# 2. Remove Start with Windows registry value
Remove-ItemProperty -Path $RunKeyPath -Name "MyLens"

# 3. Remove Start Menu & Desktop shortcuts
$startMenuFolder = Join-Path ([Environment]::GetFolderPath("Programs")) $AppName
if (Test-Path $startMenuFolder) {
    Remove-Item -Path $startMenuFolder -Recurse -Force
}

$desktopShortcut = Join-Path ([Environment]::GetFolderPath("Desktop")) "MyLens.lnk"
if (Test-Path $desktopShortcut) {
    Remove-Item -Path $desktopShortcut -Force
}

# 4. Schedule/delete app binaries cleanly (works even if running from inside $AppDir)
if (Test-Path $AppDir) {
    $tempClean = "ping 127.0.0.1 -n 2 >nul & rmdir /s /q `"$AppDir`""
    Start-Process -FilePath "cmd.exe" -ArgumentList "/c", $tempClean -WindowStyle Hidden
}

if ($PurgeUserData -and (Test-Path $InstallRoot)) {
    $purgeClean = "ping 127.0.0.1 -n 3 >nul & rmdir /s /q `"$InstallRoot`""
    Start-Process -FilePath "cmd.exe" -ArgumentList "/c", $purgeClean -WindowStyle Hidden
}

Write-Host "MyLens has been removed from your system, shortcuts, and Windows Startup." -ForegroundColor Green
if (-not $PurgeUserData) {
    Write-Host "Your Google login & theme preferences in '$InstallRoot' were preserved."
}
Write-Host ""
Start-Sleep -Seconds 2
