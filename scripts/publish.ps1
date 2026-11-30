<#
.SYNOPSIS
    Genera ejecutables de Picatron listos para distribuir (no necesitan .NET instalado).

.DESCRIPTION
    Publica Picatron como ejecutable autocontenido de un solo archivo para cada sistema indicado,
    en artifacts/<sistema>/, y lo comprime en artifacts/Picatron-<versión>-<sistema>.zip.
    La primera vez, dotnet descarga de NuGet el runtime de cada sistema (unos 30-70 MB por sistema).

.EXAMPLE
    ./scripts/publish.ps1                      # solo Windows x64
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
    Write-Host "Publicando para $rid…" -ForegroundColor Cyan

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
    # En macOS el resultado es una carpeta con el ejecutable; un solo archivo también funciona.
    dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "Falló la publicación para $rid" }

    # Los símbolos de depuración no hacen falta para usar la aplicación.
    Get-ChildItem $out -Filter *.pdb | Remove-Item -Force

    $zip = Join-Path $artifacts "Picatron-$Version-$rid.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
    $size = [math]::Round((Get-Item $zip).Length / 1MB, 1)
    Write-Host "  → $zip ($size MB)" -ForegroundColor Green
}
