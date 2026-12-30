# Publishes the program and packs it. The version has one source: <Version> in Directory.Build.props.
#   -ValidateOnly   checks version, paths and the Inno script; builds nothing and writes nothing
#   -CheckExe FILE  (with -ValidateOnly) also refuses a program file of another version
param([switch]$ValidateOnly, [string]$CheckExe)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

$propsFile = Join-Path $root 'Directory.Build.props'
$version = ([xml](Get-Content -Raw -LiteralPath $propsFile)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must be N.N.N in Directory.Build.props, got '$version'" }

$publishDir = Join-Path $root "artifacts\publish\win-x64\$version"
$exePath = Join-Path $publishDir 'Propeton.Next.exe'
$setupName = "PropetonNext-Setup-$version.exe"
$setupPath = Join-Path $root "INSTALLEREND\$setupName"
$iss = Join-Path $root 'installer\PropetonNext.iss'

# The Inno script takes the version and the folder from here; a value written into it would silently win.
$issText = Get-Content -Raw -LiteralPath $iss
if ($issText -match '(?m)^\s*#define\s+(MyAppVersion|SrcDir)\b') { throw "installer\PropetonNext.iss must not define $($Matches[1])" }
foreach ($need in 'OutputBaseFilename=PropetonNext-Setup-{#MyAppVersion}', 'OutputDir=..\INSTALLEREND', 'Source: "{#SrcDir}\Propeton.Next.exe"', 'VersionInfoVersion={#MyAppVersion}.0') {
    if (-not $issText.Contains($need)) { throw "installer\PropetonNext.iss is missing: $need" }
}

function Get-Core([string]$text) { if ($text -match '^\s*(\d+\.\d+\.\d+)') { return $Matches[1] }; return '' }
function Assert-ProgramVersion([string]$file) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Program file is missing: $file" }
    $info = (Get-Item -LiteralPath $file).VersionInfo
    if ((Get-Core $info.FileVersion) -ne $version -or (Get-Core $info.ProductVersion) -ne $version) {
        throw "Refusing to package: $file is version '$($info.FileVersion)' / '$($info.ProductVersion)', expected $version"
    }
}

if ($CheckExe -and -not $ValidateOnly) { throw '-CheckExe is used with -ValidateOnly only' }
if ($ValidateOnly) {
    if ($CheckExe) { Assert-ProgramVersion $CheckExe }
    Write-Output "version=$version"
    Write-Output "publish=$publishDir"
    Write-Output "setup=$setupPath"
    return
}

Set-Location $root
$dotnetRoot = & "$PSScriptRoot\Find-Dotnet.ps1"
$env:DOTNET_ROOT = $dotnetRoot
$env:PATH = "$dotnetRoot;$env:PATH"
$compilerPath = Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'
if (-not (Test-Path -LiteralPath $compilerPath -PathType Leaf)) { throw "Inno Setup compiler is missing: $compilerPath" }

# Nothing left over from an earlier publish can be packed.
if (Test-Path -LiteralPath $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
& dotnet publish .\src\Propeton.Desktop\Propeton.Desktop.csproj `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:IncludeAllContentForSelfExtract=true `
    -p:DebugType=None -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
Assert-ProgramVersion $exePath

$started = (Get-Date).ToUniversalTime().AddSeconds(-2)
& $compilerPath "/DMyAppVersion=$version" "/DSrcDir=$publishDir" $iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed with exit code $LASTEXITCODE" }
if (-not (Test-Path -LiteralPath $setupPath -PathType Leaf)) { throw "Installer output is missing: $setupPath" }
if ((Get-Item -LiteralPath $setupPath).LastWriteTimeUtc -lt $started) { throw "Installer was not written by this build: $setupPath" }

$hash = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash.ToLower()
$hashFile = "$setupPath.sha256.txt"
[IO.File]::WriteAllText($hashFile, "$hash *$setupName`n")
Write-Host "Installer: $setupPath"
Write-Host "SHA-256:   $hash"
Write-Host "Checksum:  $hashFile"
