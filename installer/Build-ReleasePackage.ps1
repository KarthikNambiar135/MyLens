param(
    [string]$OutputDir = (Join-Path (Split-Path $PSScriptRoot -Parent) "dist")
)

$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path $PSScriptRoot -Parent
$Proj = Join-Path $RepoRoot "src\MyLens\MyLens.csproj"
$StageDir = Join-Path $OutputDir "stage_MyLens_win_x64"
$AppStageDir = Join-Path $StageDir "app"
$ZipPath = Join-Path $OutputDir "MyLens-win-x64.zip"

if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $AppStageDir | Out-Null

Write-Host "Publishing standalone single-file MyLens (win-x64, self-contained)..."
& dotnet publish $Proj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -p:AllowedReferenceRelatedFileExtensions=none `
    -o $AppStageDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed ($LASTEXITCODE)."
}

Copy-Item (Join-Path $PSScriptRoot "Install MyLens.bat") -Destination $StageDir -Force
Copy-Item (Join-Path $PSScriptRoot "Install-MyLens.ps1") -Destination $StageDir -Force
Copy-Item (Join-Path $PSScriptRoot "Uninstall MyLens.bat") -Destination $StageDir -Force
Copy-Item (Join-Path $PSScriptRoot "Uninstall-MyLens.ps1") -Destination $StageDir -Force
Copy-Item (Join-Path $PSScriptRoot "QUICKSTART.txt") -Destination $StageDir -Force

if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
Compress-Archive -Path (Join-Path $StageDir "*") -DestinationPath $ZipPath -CompressionLevel Optimal
Remove-Item $StageDir -Recurse -Force

$zipInfo = Get-Item $ZipPath
Write-Host "Created release archive: $($zipInfo.FullName) ($([math]::Round($zipInfo.Length / 1MB, 1)) MB)" -ForegroundColor Green
