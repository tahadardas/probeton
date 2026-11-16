$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$root = & "$PSScriptRoot\Find-Dotnet.ps1"; $env:DOTNET_ROOT = $root; $env:PATH = "$root;$env:PATH"
dotnet publish .\src\Propeton.Desktop\Propeton.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\artifacts\win-x64
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
Write-Host 'Output: artifacts\win-x64\Propeton.Next.exe (live PLC commands are fail-closed; see docs\COMMAND_VERIFICATION_MATRIX.md).'
