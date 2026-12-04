<#
.SYNOPSIS
    Builds Picatron executables ready to distribute (no .NET install needed).

.DESCRIPTION
    Publishes Picatron as a self-contained single-file executable for each given system,
    in artifacts/<system>/, and zips it into artifacts/Picatron-<version>-<system>.zip.
    The first time, dotnet downloads each system's runtime from NuGet (about 30-70 MB per system).

.EXAMPLE
    ./scripts/publish.ps1                      # Windows x64 only
    ./scripts/publish.ps1 -Runtimes win-x64,linux-x64,osx-arm64 -Version 1.0.0
#>
param(
    [string[]] $Runtimes = @('win-x64'),
    [string] $Version = '1.0.0',
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/Picatron/Picatron.csproj'
$artifacts = Join-Path $root 'artifacts'
New-Item -ItemType Directory -Force $artifacts | Out-Null

foreach ($rid in $Runtimes) {
    $out = Join-Path $artifacts $rid
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    Write-Host "Publishing for $rid…" -ForegroundColor Cyan

    $args = @(
        'publish', $project,
        '-c', $Configuration,
        '-r', $rid,
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        "-p:Version=$Version",
        '-o', $out
    )
    # On macOS the result is a folder with the executable; a single file works too.
    dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "Publishing failed for $rid" }

    # Debug symbols aren't needed to use the app.
    Get-ChildItem $out -Filter *.pdb | Remove-Item -Force

    $zip = Join-Path $artifacts "Picatron-$Version-$rid.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
    $size = [math]::Round((Get-Item $zip).Length / 1MB, 1)
    Write-Host "  → $zip ($size MB)" -ForegroundColor Green
}
