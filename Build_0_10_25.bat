@echo off
cd /d D:\pimakina
set DOTNET_ROOT=%USERPROFILE%\.dotnet
set PATH=%USERPROFILE%\.dotnet;%PATH%
set LOG=artifacts\build_0_10_25.log
echo START %DATE% %TIME% > %LOG%
echo === ACTIVATE === >> %LOG%
dotnet publish tools\Activate -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o ActivateTool >> %LOG% 2>&1
echo ACTIVATE_EXIT=%ERRORLEVEL% >> %LOG%
dotnet build tools\RecoveryIssuer -c Release >> %LOG% 2>&1
echo RISSUER_EXIT=%ERRORLEVEL% >> %LOG%
echo === BUILD === >> %LOG%
dotnet build Propeton.Next.slnx -c Release >> %LOG% 2>&1
echo BUILD_EXIT=%ERRORLEVEL% >> %LOG%
dotnet run --project tests\Propeton.SmokeTests -c Release --no-build >> %LOG% 2>&1
echo SMOKE_EXIT=%ERRORLEVEL% >> %LOG%
dotnet run --project tests\Propeton.UiSmoke -c Release --no-build >> %LOG% 2>&1
echo UISMOKE_EXIT=%ERRORLEVEL% >> %LOG%
dotnet publish src\Propeton.Desktop -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true -p:DebugType=None -o artifacts\win-x64-final67 >> %LOG% 2>&1
echo PUBLISH_EXIT=%ERRORLEVEL% >> %LOG%
"%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" installer\PropetonNext.iss >> %LOG% 2>&1
echo ISCC_EXIT=%ERRORLEVEL% >> %LOG%
certutil -hashfile INSTALLEREND\PropetonNext-Setup-0.10.25.exe SHA256 >> %LOG% 2>&1
echo DONE >> %LOG%
