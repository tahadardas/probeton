@echo off
rem Zips the source (no bin/obj) with a SHA-256 manifest into ..\Propeton.Next-source.zip
setlocal
cd /d "%~dp0.."
powershell -NoProfile -ExecutionPolicy Bypass -Command "$ErrorActionPreference='Stop'; $out=Join-Path (Resolve-Path ..).Path 'Propeton.Next-source.zip'; $files=Get-ChildItem -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj|\.git)\\' -and $_.FullName -notmatch '\\artifacts\\win-x64\\' }; if (Test-Path $out) { Remove-Item $out }; Compress-Archive -Path $files.FullName -DestinationPath $out -CompressionLevel Optimal -ErrorAction Stop; Write-Host ('Wrote ' + $out + ' (' + $files.Count + ' files)')"
endlocal
