# Builds the portable version of Picatron: dist\Picatron-<version>-win-x64.zip
# Requirements on the target computer: Windows 10/11 x64 and the .NET 8 desktop runtime
# (https://dotnet.microsoft.com/download/dotnet/8.0 -> ".NET Desktop Runtime").
#
# Usage:  powershell -ExecutionPolicy Bypass -File build\publish-portable.ps1
#
# Keep this file ASCII-only: Windows PowerShell 5.1 reads scripts without a BOM in the
# system ANSI code page, so any non-ASCII character would be garbled on most computers.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\Picatron\Picatron.csproj'
[xml]$csproj = Get-Content $project
$version = ($csproj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
$name = "Picatron-$version-win-x64"
$dist = Join-Path $root 'dist'
$out = Join-Path $dist $name
$zip = Join-Path $dist "$name.zip"

Write-Host "Publishing Picatron $version (Release, win-x64, ReadyToRun)..."
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }
New-Item -ItemType Directory -Force $dist | Out-Null
dotnet publish $project -c Release -o $out -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

# LibVLC ships binaries for other architectures that aren't used on x64.
foreach ($arch in 'win-x86', 'win-arm64') {
    $p = Join-Path $out "libvlc\$arch"
    if (Test-Path $p) { Remove-Item $p -Recurse -Force }
}

Copy-Item (Join-Path $root 'README.md') $out
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $out 'LICENSE.txt')
$instructions = @"
Picatron $version - portable version for Windows 10/11 (x64)

1. Unzip this folder wherever you like (for example in Documents or on a USB drive).
2. Open Picatron.exe.

It needs the .NET 8 desktop runtime. If Windows says it's missing, download it from
https://dotnet.microsoft.com/download/dotnet/8.0 (".NET Desktop Runtime 8", x64) and install it.

Picatron stores its settings, albums and library in %APPDATA%\Picatron, and its index cache
and undo history in %LOCALAPPDATA%\Picatron. To uninstall, delete this folder and, if you
want, those two as well.
"@
[IO.File]::WriteAllText((Join-Path $out 'INSTRUCTIONS.txt'), ($instructions -replace "`r?`n", "`r`n"), (New-Object Text.UTF8Encoding $true))

# Entries are added one by one with standard "/" paths: in Windows PowerShell 5.1 both
# Compress-Archive and ZipFile.CreateFromDirectory write "\", which some unzip tools show
# as flat file names.
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in Get-ChildItem $out -Recurse -File) {
        $entry = $name + '/' + $file.FullName.Substring($out.Length + 1).Replace('\', '/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entry, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
}
finally { $archive.Dispose() }
$size = (Get-Item $zip).Length / 1MB
Write-Host ("Done: {0} ({1:N1} MB)" -f $zip, $size)
