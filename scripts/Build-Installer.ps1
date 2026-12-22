$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

$dotnetRoot = & "$PSScriptRoot\Find-Dotnet.ps1"
$env:DOTNET_ROOT = $dotnetRoot
$env:PATH = "$dotnetRoot;$env:PATH"

$publishDir = Join-Path (Get-Location) 'artifacts\win-x64-final81'
$exePath = Join-Path $publishDir 'Propeton.Next.exe'
$setupPath = Join-Path (Get-Location) 'INSTALLEREND\PropetonNext-Setup-0.10.39.exe'
$compilerPath = Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'

# The program carries the same version number as its installer.
$version = [regex]::Match((Get-Content -Raw .\installer\PropetonNext.iss), '#define MyAppVersion "([0-9.]+)"').Groups[1].Value
if (-not $version) { throw 'MyAppVersion not found in installer\PropetonNext.iss' }

& dotnet publish .\src\Propeton.Desktop\Propeton.Desktop.csproj `
    -c Release -r win-x64 --self-contained true `
    -p:Version=$version `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:IncludeAllContentForSelfExtract=true `
    -p:DebugType=None -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    throw "Published application is missing: $exePath"
}
if ((Get-Item -LiteralPath $exePath).Length -lt 50MB) {
    throw "Published application is unexpectedly small; refusing to package: $exePath"
}
if (-not (Test-Path -LiteralPath $compilerPath -PathType Leaf)) {
    throw "Inno Setup compiler is missing: $compilerPath"
}

& $compilerPath .\installer\PropetonNext.iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed with exit code $LASTEXITCODE" }
if (-not (Test-Path -LiteralPath $setupPath -PathType Leaf)) {
    throw "Installer output is missing: $setupPath"
}

$hash = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash
$hashFile = "$setupPath.sha256.txt"
"$hash  $(Split-Path -Leaf $setupPath)" | Set-Content -LiteralPath $hashFile -Encoding ascii
Write-Host "Installer: $setupPath"
Write-Host "SHA-256:   $hash"
Write-Host "Checksum:  $hashFile"
