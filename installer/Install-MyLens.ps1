param(
    [switch]$Silent,
    [switch]$ForceDownload
)

$ErrorActionPreference = "Stop"

$AppName = "MyLens"
$InstallRoot = Join-Path $env:LOCALAPPDATA "MyLens"
$AppDir = Join-Path $InstallRoot "app"
$TargetExe = Join-Path $AppDir "MyLens.exe"
$ReleaseZipUrl = "https://github.com/KarthikNambiar135/MyLens/releases/latest/download/MyLens-win-x64.zip"

Write-Host ""
Write-Host "=========================================" -ForegroundColor Green
Write-Host "           MyLens Installer              " -ForegroundColor Green
Write-Host "=========================================" -ForegroundColor Green
Write-Host ""

# Clear Mark-of-the-Web on downloaded installer files cleanly if possible
try {
    Get-ChildItem -Path $PSScriptRoot -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue
} catch { }

# 1. Stop any running MyLens instance cleanly before updating binaries
$running = Get-Process -Name "MyLens" -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Closing running MyLens tray instance..."
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 700
}

New-Item -ItemType Directory -Force -Path $AppDir | Out-Null

# 2. Locate payload:
#    A) Bundled MyLens.exe right beside this script or in .\app\ (GitHub Release ZIP flow)
#    B) Repo source build via .NET 8 SDK (developer flow)
#    C) Fallback: download latest GitHub Release ZIP automatically (source ZIP on non-dev PC)
$bundledExeDirect = Join-Path $PSScriptRoot "MyLens.exe"
$bundledExeSubdir = Join-Path $PSScriptRoot "app\MyLens.exe"
$repoProj = Join-Path (Split-Path $PSScriptRoot -Parent) "src\MyLens\MyLens.csproj"

if (-not $ForceDownload -and (Test-Path $bundledExeDirect)) {
    Write-Host "Installing bundled MyLens binary to $AppDir..."
    Copy-Item -Path $bundledExeDirect -Destination $TargetExe -Force
}
elseif (-not $ForceDownload -and (Test-Path $bundledExeSubdir)) {
    Write-Host "Installing bundled MyLens package to $AppDir..."
    Copy-Item -Path (Join-Path $PSScriptRoot "app\*") -Destination $AppDir -Recurse -Force
}
elseif (-not $ForceDownload -and (Test-Path $repoProj) -and (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Host "Building MyLens from source (.NET SDK detected)..."
    & dotnet publish $repoProj -c Release -r win-x64 --self-contained false -o $AppDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }
}
else {
    Write-Host "Downloading latest MyLens standalone release from GitHub..."
    $tmpZip = Join-Path $env:TEMP ("MyLens-install-" + [Guid]::NewGuid().ToString("N") + ".zip")
    $tmpExtract = Join-Path $env:TEMP ("MyLens-extract-" + [Guid]::NewGuid().ToString("N"))
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $ReleaseZipUrl -OutFile $tmpZip -UseBasicParsing
        Expand-Archive -Path $tmpZip -DestinationPath $tmpExtract -Force

        $downloadedExe = Get-ChildItem -Path $tmpExtract -Filter "MyLens.exe" -Recurse | Select-Object -First 1
        if (-not $downloadedExe) {
            throw "Downloaded release archive did not contain MyLens.exe."
        }
        $sourcePayloadDir = $downloadedExe.Directory.FullName
        Copy-Item -Path (Join-Path $sourcePayloadDir "*") -Destination $AppDir -Recurse -Force
    }
    finally {
        if (Test-Path $tmpZip) { Remove-Item $tmpZip -Force -ErrorAction SilentlyContinue }
        if (Test-Path $tmpExtract) { Remove-Item $tmpExtract -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

if (-not (Test-Path $TargetExe)) {
    throw "Installation failed: $TargetExe was not found."
}

# Copy uninstaller scripts right into the installed app folder for easy later removal
Copy-Item -Path (Join-Path $PSScriptRoot "Uninstall MyLens.bat") -Destination (Join-Path $AppDir "Uninstall MyLens.bat") -Force -ErrorAction SilentlyContinue
Copy-Item -Path (Join-Path $PSScriptRoot "Uninstall-MyLens.ps1") -Destination (Join-Path $AppDir "Uninstall-MyLens.ps1") -Force -ErrorAction SilentlyContinue
Copy-Item -Path (Join-Path $PSScriptRoot "QUICKSTART.txt") -Destination (Join-Path $AppDir "QUICKSTART.txt") -Force -ErrorAction SilentlyContinue

try {
    Get-ChildItem -Path $AppDir -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue
} catch { }

# 3. Create Start Menu & Desktop shortcuts
$wsh = New-Object -ComObject WScript.Shell

$startMenuPrograms = [Environment]::GetFolderPath("Programs")
$startMenuFolder = Join-Path $startMenuPrograms $AppName
New-Item -ItemType Directory -Force -Path $startMenuFolder | Out-Null

$appShortcut = $wsh.CreateShortcut((Join-Path $startMenuFolder "MyLens.lnk"))
$appShortcut.TargetPath = $TargetExe
$appShortcut.WorkingDirectory = $AppDir
$appShortcut.Description = "MyLens - Instant Circle to Search & Snipping Tool (Ctrl+PrintScreen)"
$appShortcut.Save()

$uninstShortcut = $wsh.CreateShortcut((Join-Path $startMenuFolder "Uninstall MyLens.lnk"))
$uninstShortcut.TargetPath = Join-Path $AppDir "Uninstall MyLens.bat"
$uninstShortcut.WorkingDirectory = $AppDir
$uninstShortcut.Description = "Uninstall MyLens"
$uninstShortcut.Save()

$desktopPath = [Environment]::GetFolderPath("Desktop")
if (Test-Path $desktopPath) {
    $desktopShortcut = $wsh.CreateShortcut((Join-Path $desktopPath "MyLens.lnk"))
    $desktopShortcut.TargetPath = $TargetExe
    $desktopShortcut.WorkingDirectory = $AppDir
    $desktopShortcut.Description = "MyLens - Launch into System Tray (Ctrl+PrintScreen)"
    $desktopShortcut.Save()
}

# 4. Launch MyLens once so it sits in the system tray immediately
Write-Host ""
Write-Host "Starting MyLens in your system tray..." -ForegroundColor Cyan
Start-Process -FilePath $TargetExe -WorkingDirectory $AppDir

Write-Host ""
Write-Host "MyLens installed successfully!" -ForegroundColor Green
Write-Host "  - Look in your bottom-right System Tray (click the ^ arrow if hidden)."
Write-Host "  - Right-click the MyLens icon -> check 'Start with Windows' to run on every boot."
Write-Host "  - Press Ctrl + PrintScreen anytime to freeze screen and search with Google Lens."
Write-Host ""
if (-not $Silent) {
    Start-Sleep -Seconds 3
}
