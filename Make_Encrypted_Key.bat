@echo off
setlocal
cd /d D:\pimakina
set DOTNET_ROOT=%USERPROFILE%\.dotnet
set PATH=%USERPROFILE%\.dotnet;%PATH%
if not exist secrets\license_private.key ( echo secrets\license_private.key not found. & pause & exit /b 1 )
echo This encrypts your signing key so it is not stored as plain text.
set "KP="
set /p KP=Enter a password for the key: 
if "%KP%"=="" ( echo No password entered. & pause & exit /b 1 )
dotnet run --project tools\RecoveryIssuer -c Release -- encryptkey secrets\license_private.key "%KP%" secrets\license_private.key.enc
if errorlevel 1 ( echo Encrypt failed. & pause & exit /b 2 )
dotnet run --project tools\RecoveryIssuer -c Release -- checkenc secrets\license_private.key.enc "%KP%"
echo.
echo Done. Created secrets\license_private.key.enc
echo After you confirm Activate opens with this password, you may delete secrets\license_private.key (keep a safe backup).
set "KP="
pause
