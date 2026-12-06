# Builds the Windows installer with Velopack.
#
# Prerequisites (one time):
#   dotnet tool install --global vpk --version 1.2.0
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File scripts\pack-windows.ps1 [-Version x.y.z] [-OutputDirectory path] [-SkipPack] [-SkipPublish]
#
# Output: artifacts\releases\LabelForge-win-Setup.exe (plus the update packages
# Velopack uses for delta auto-updates once a distribution feed exists).

param(
    [string]$Version,
    [string]$OutputDirectory,
    [string]$VelopackDirectory,
    [switch]$SkipPack,
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$velopackEntryPoint = & (Join-Path $PSScriptRoot 'check-velopack-notices.ps1') -VelopackDirectory $VelopackDirectory
$projectPath = Join-Path $root "src\LabelForge.App\LabelForge.App.csproj"
if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$project = Get-Content -LiteralPath $projectPath
    $Version = [string]($project.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
}
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
    throw "Version must use x.y.z or x.y.z-prerelease format."
}
$mcpProjectPath = Join-Path $root "src\LabelForge.Mcp\LabelForge.Mcp.csproj"
$publishDir = Join-Path $root "artifacts\publish\win-x64"
$releaseDir = if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    Join-Path $root "artifacts\releases"
} elseif ([System.IO.Path]::IsPathRooted($OutputDirectory)) {
    $OutputDirectory
} else {
    Join-Path $root $OutputDirectory
}

if ($SkipPack -and $SkipPublish) {
    throw "Cannot specify both -SkipPack and -SkipPublish."
}

if (-not $SkipPublish) {
    if (Test-Path -LiteralPath $publishDir) {
        Remove-Item -LiteralPath $publishDir -Recurse -Force
    }

    Write-Host "Publishing self-contained win-x64 build..."
    dotnet publish $projectPath `
        -c Release -r win-x64 --self-contained true -p:Version=$Version -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

    Write-Host "Publishing companion LabelForge.Mcp stdio server..."
    dotnet publish $mcpProjectPath `
        -c Release -r win-x64 --self-contained true -p:Version=$Version -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish (LabelForge.Mcp) failed" }
} else {
    if (-not (Test-Path -LiteralPath (Join-Path $publishDir "LabelForge.App.exe"))) {
        throw "Missing published binaries in $publishDir. Run without -SkipPublish first."
    }
}

& (Join-Path $PSScriptRoot 'check-third-party-notices.ps1') -PublishDirectory $publishDir

if ($SkipPack) {
    Write-Host "Publish complete (packaging skipped). Binaries at: $publishDir"
    return
}

# Shown by Setup while it installs; regenerate with make-installer-splash.ps1.
$splashImage = Join-Path $PSScriptRoot "installer-splash.png"
if (-not (Test-Path -LiteralPath $splashImage)) { throw "Missing installer splash: $splashImage" }

Write-Host "Packing installer with Velopack..."
dotnet $velopackEntryPoint pack --packId LabelForge --packVersion $Version --packDir $publishDir `
    --mainExe LabelForge.App.exe --packTitle "LabelForge" --splashImage $splashImage --outputDir $releaseDir
if ($LASTEXITCODE -ne 0) { throw "vpk pack failed" }

Write-Host "Done. Installer at: $releaseDir"
