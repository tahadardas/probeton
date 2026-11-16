# Locates a dotnet.exe that has a .NET 10 SDK and prints its folder. Order: PATH, %DOTNET_ROOT%, per-user install, legacy tools folder.
$candidates = @()
$onPath = Get-Command dotnet -ErrorAction SilentlyContinue
if ($onPath) { $candidates += (Split-Path $onPath.Source) }
if ($env:DOTNET_ROOT) { $candidates += $env:DOTNET_ROOT }
$candidates += "$env:USERPROFILE\.dotnet", "$env:ProgramFiles\dotnet", 'D:\PetraERP\.tools\dotnet\10.0.402'
foreach ($c in ($candidates | Select-Object -Unique)) {
    $exe = Join-Path $c 'dotnet.exe'
    if (Test-Path $exe) {
        $sdks = & $exe --list-sdks 2>$null
        if ($sdks -match '^10\.') { return $c }
    }
}
throw 'No .NET 10 SDK found. Install it from https://dotnet.microsoft.com/download/dotnet/10.0 (SDK, x64).'
