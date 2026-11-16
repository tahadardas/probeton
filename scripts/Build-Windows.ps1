# Clean restore + Release build + automated checks. Windows only. Production-PLC write is NOT enabled by this script.
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$root = & "$PSScriptRoot\Find-Dotnet.ps1"
$env:DOTNET_ROOT = $root; $env:PATH = "$root;$env:PATH"; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet --info | Select-String 'Version:' | Select-Object -First 1
dotnet restore .\Propeton.Next.slnx;                                   if ($LASTEXITCODE -ne 0) { throw 'Restore failed' }
dotnet build .\Propeton.Next.slnx -c Release --no-restore;             if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
dotnet run --project .\tests\Propeton.SmokeTests -c Release --no-build; if ($LASTEXITCODE -ne 0) { throw 'Smoke tests failed' }
dotnet run --project .\tests\Propeton.UiSmoke -c Release --no-build;    if ($LASTEXITCODE -ne 0) { throw 'UI smoke failed' }
Write-Host 'Build and tests passed. Production-PLC write is NOT enabled.' -ForegroundColor Green
