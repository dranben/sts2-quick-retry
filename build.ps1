# Builds QuickRetry and installs it into the game's mods directory.
# Usage: .\build.ps1 [-GameDir "E:\SteamLibrary\steamapps\common\Slay the Spire 2"] [-NoInstall]
param(
    [string]$GameDir = "E:\SteamLibrary\steamapps\common\Slay the Spire 2",
    [switch]$NoInstall
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot

dotnet build "$root\QuickRetry.csproj" -c Release -p:GameDir="$GameDir"
if ($LASTEXITCODE -ne 0) { throw "Build failed" }

$stage = Join-Path $root "dist\mods\QuickRetry"
if (Test-Path (Join-Path $root "dist")) { Remove-Item -Recurse -Force (Join-Path $root "dist") }
New-Item -ItemType Directory -Force $stage | Out-Null

Copy-Item "$root\bin\Release\QuickRetry.dll" $stage
Copy-Item "$root\mod\QuickRetry.json" $stage

Write-Host "Staged mod at $stage"

# Keep the Steam Workshop payload in sync
$workshopContent = Join-Path $root "workshop\content"
if (Test-Path (Split-Path $workshopContent)) {
    New-Item -ItemType Directory -Force $workshopContent | Out-Null
    Copy-Item "$stage\*" $workshopContent -Force
    Write-Host "Refreshed workshop content at $workshopContent"
}

if (-not $NoInstall) {
    $target = Join-Path $GameDir "mods\QuickRetry"
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item "$stage\*" $target -Force
    Write-Host "Installed to $target"
}
