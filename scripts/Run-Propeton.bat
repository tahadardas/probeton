@echo off
setlocal
cd /d "%~dp0.."
where dotnet >nul 2>&1
if errorlevel 1 (echo .NET 10 SDK is required. & pause & exit /b 1)
dotnet run --project "src\Propeton.Desktop\Propeton.Desktop.csproj" -c Release
if errorlevel 1 pause
