@echo off
rem Run Propeton Next (Simulator only - no PLC connection, no writes) using the local .NET 10 SDK.
setlocal
set "DOTNET_ROOT=%USERPROFILE%\.dotnet"
if not exist "%DOTNET_ROOT%\dotnet.exe" (
  echo dotnet.exe not found at %DOTNET_ROOT%. Edit DOTNET_ROOT in this file.
  pause & exit /b 1
)
set "PATH=%DOTNET_ROOT%;%PATH%"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
cd /d "%~dp0.."
echo [1/3] Building...
dotnet build Propeton.Next.slnx -c Release -v q --nologo
if errorlevel 1 (echo BUILD FAILED & pause & exit /b 1)
echo [2/3] Smoke tests...
dotnet run --project tests\Propeton.SmokeTests -c Release --no-build
if errorlevel 1 (echo TESTS FAILED & pause & exit /b 1)
echo [3/3] Starting UI (Simulator mode)...
start "" dotnet run --project src\Propeton.Desktop\Propeton.Desktop.csproj -c Release --no-build
endlocal
