@echo off
rem Builds (if needed) and starts Propeton Next. Live PLC commands are fail-closed.
setlocal
cd /d "%~dp0.."
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Build-Windows.ps1"
if errorlevel 1 (echo BUILD/TESTS FAILED & pause & exit /b 1)
start "" "src\Propeton.Desktop\bin\Release\net10.0-windows\Propeton.Next.exe"
endlocal
