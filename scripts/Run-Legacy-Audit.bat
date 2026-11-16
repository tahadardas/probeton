@echo off
setlocal
cd /d "%~dp0.."
if not exist "..\propeton" (echo Legacy folder not found: ..\propeton & pause & exit /b 1)
python tools\legacy_audit.py "..\propeton" --out "artifacts\legacy-analysis"
if errorlevel 1 pause
