# Builds "SoundCloud Downloader.exe": one self-contained file for 64-bit Windows 10/11 that runs
# without installing .NET. Needs the .NET 8 SDK (https://dotnet.microsoft.com/download).
#
#   powershell -ExecutionPolicy Bypass -File windows\build.ps1
#
# The .exe lands in build\windows\.

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'build\windows'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error 'The .NET SDK is missing. Install the .NET 8 SDK from https://dotnet.microsoft.com/download and run this again.'
}

dotnet publish (Join-Path $PSScriptRoot 'SoundCloudDownloader\SoundCloudDownloader.csproj') `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output $output `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None
if ($LASTEXITCODE -ne 0) {
    Write-Error "dotnet publish failed with exit code $LASTEXITCODE."
}

$exe = Join-Path $output 'SoundCloud Downloader.exe'
$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "Built $exe ($size MB)"
