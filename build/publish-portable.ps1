# Genera la versión portable de Picatron: dist\Picatron-<versión>-win-x64.zip
# Requisitos en el equipo de destino: Windows 10/11 x64 y el runtime de escritorio de .NET 8
# (https://dotnet.microsoft.com/download/dotnet/8.0 → «.NET Desktop Runtime»).
#
# Uso:  powershell -ExecutionPolicy Bypass -File build\publish-portable.ps1

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\Picatron\Picatron.csproj'
[xml]$csproj = Get-Content $project
$version = ($csproj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
$name = "Picatron-$version-win-x64"
$dist = Join-Path $root 'dist'
$out = Join-Path $dist $name
$zip = Join-Path $dist "$name.zip"

Write-Host "Publicando Picatron $version (Release, win-x64, ReadyToRun)…"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }
dotnet publish $project -c Release -o $out -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish falló ($LASTEXITCODE)" }

# LibVLC trae binarios de otras arquitecturas que en x64 no se usan.
foreach ($arch in 'win-x86', 'win-arm64') {
    $p = Join-Path $out "libvlc\$arch"
    if (Test-Path $p) { Remove-Item $p -Recurse -Force }
}

Copy-Item (Join-Path $root 'README.md') $out
@"
Picatron $version — versión portable para Windows 10/11 (x64)

1. Descomprime esta carpeta donde quieras (por ejemplo en Documentos o en una memoria USB).
2. Abre Picatron.exe.

Necesita el runtime de escritorio de .NET 8. Si Windows avisa de que falta, descárgalo de
https://dotnet.microsoft.com/download/dotnet/8.0 («.NET Desktop Runtime 8», x64) e instálalo.

Picatron guarda su índice y ajustes en %LOCALAPPDATA%\Picatron. Para desinstalar, borra esta carpeta
y, si quieres, también esa.
"@ | Set-Content (Join-Path $out 'LEEME.txt') -Encoding utf8

Compress-Archive -Path $out -DestinationPath $zip -CompressionLevel Optimal
$size = (Get-Item $zip).Length / 1MB
Write-Host ("Listo: {0} ({1:N1} MB)" -f $zip, $size)
