@echo off
rem Compiles SerialTap.cs with the .NET Framework compiler that ships with Windows (works on XP SP3 with .NET 4.0 too).
setlocal
cd /d "%~dp0"
set CSC=
if exist "%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if "%CSC%"=="" if exist "%WINDIR%\Microsoft.NET\Framework\v3.5\csc.exe" set CSC=%WINDIR%\Microsoft.NET\Framework\v3.5\csc.exe
if "%CSC%"=="" if exist "%WINDIR%\Microsoft.NET\Framework\v2.0.50727\csc.exe" set CSC=%WINDIR%\Microsoft.NET\Framework\v2.0.50727\csc.exe
if "%CSC%"=="" (
  echo No .NET Framework compiler found. Install .NET Framework 4.0 ^(supports XP SP3^) or copy the prebuilt bin\ProbetonSerialTap.exe.
  pause & exit /b 1
)
if not exist bin mkdir bin
"%CSC%" /nologo /target:exe /platform:x86 /optimize+ /out:bin\ProbetonSerialTap.exe SerialTap.cs
if errorlevel 1 (echo BUILD FAILED & pause & exit /b 1)
echo Built bin\ProbetonSerialTap.exe
endlocal
