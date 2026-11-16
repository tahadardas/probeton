@echo off
rem ============================================================================================
rem  Probeton Serial Tap - LISTEN ONLY. Windows XP SP3 compatible (needs .NET Framework 4.0).
rem  All choices are numbers. Serial settings are read from PROBETON.INI [OMRON] so they match
rem  the legacy program exactly. This tool never transmits and never opens the Probeton port.
rem ============================================================================================
setlocal EnableExtensions EnableDelayedExpansion
cd /d "%~dp0"
title Probeton Serial Tap - LISTEN ONLY
if not defined PTAP_EXE set "PTAP_EXE=bin\ProbetonSerialTap.exe"
set "EXE=%PTAP_EXE%"

rem ---- 1. find PROBETON.INI (argument 1, this folder, parent folders, C:\Probeton)
set "INI="
if not "%~1"=="" if exist "%~1" set "INI=%~1"
if not defined INI if exist "%~dp0PROBETON.INI" set "INI=%~dp0PROBETON.INI"
if not defined INI if exist "%~dp0..\PROBETON.INI" set "INI=%~dp0..\PROBETON.INI"
if not defined INI if exist "%~dp0..\..\Probeton\PROBETON.INI" set "INI=%~dp0..\..\Probeton\PROBETON.INI"
if not defined INI if exist "C:\Probeton\PROBETON.INI" set "INI=C:\Probeton\PROBETON.INI"

rem ---- 2. defaults, then override from the INI [OMRON] section
set "BAUD=19200"
set "PAR=E"
set "DATA=7"
set "STOP=2"
set "PRODPORT=6"
set "SRC=built-in defaults (PROBETON.INI not found)"
set "INIBAUD=19200"
set "INIPAR=E"
set "INIDATA=7"
set "INISTOP=2"
set "RAWSET="
set "RAWPORT="
if defined INI (
  set "SEC="
  for /f "usebackq tokens=1,* delims==" %%A in ("!INI!") do (
    set "K=%%A"
    if "!K:~0,1!"=="[" (
      set "SEC=!K!"
    ) else if /i "!SEC!"=="[OMRON]" (
      if /i "!K!"=="Settings" set "RAWSET=%%B"
      if /i "!K!"=="Port" set "RAWPORT=%%B"
    )
  )
  set "SRC=PROBETON.INI [OMRON]"
)
if defined RAWPORT (
  for /f "tokens=1" %%P in ("!RAWPORT!") do set "RAWPORT=%%P"
  echo !RAWPORT!| findstr /r /x "[0-9] [0-9][0-9] [0-9][0-9][0-9]" >nul
  if errorlevel 1 (echo WARNING: INI Port value "!RAWPORT!" is not a number - ignored.) else set "PRODPORT=!RAWPORT!"
)
if defined RAWSET (
  set "T1="
  set "T2="
  set "T3="
  set "T4="
  for /f "tokens=1-4 delims=, " %%a in ("!RAWSET!") do (set "T1=%%a" & set "T2=%%b" & set "T3=%%c" & set "T4=%%d")
  set "OKINI=1"
  for %%B in (1200 2400 4800 9600 19200 38400 57600 115200) do if "!T1!"=="%%B" set "BAUDOK=1"
  if not defined BAUDOK set "OKINI=0"
  if /i not "!T2!"=="N" if /i not "!T2!"=="E" if /i not "!T2!"=="O" set "OKINI=0"
  if not "!T3!"=="7" if not "!T3!"=="8" set "OKINI=0"
  if not "!T4!"=="1" if not "!T4!"=="2" set "OKINI=0"
  if "!OKINI!"=="1" (
    set "BAUD=!T1!"
    set "PAR=!T2!"
    set "DATA=!T3!"
    set "STOP=!T4!"
  ) else (
    echo WARNING: INI Settings "!RAWSET!" is not valid - using built-in defaults 19200,E,7,2.
    set "SRC=built-in defaults (INI Settings invalid)"
  )
)
set "INIBAUD=!BAUD!"
set "INIPAR=!PAR!"
set "INIDATA=!DATA!"
set "INISTOP=!STOP!"

:MAIN
cls
echo ==================================================================
echo   PROBETON SERIAL TAP  -  LISTEN ONLY  (never sends anything)
echo ==================================================================
if defined INI (echo   INI file  : !INI!) else (echo   INI file  : not found)
echo   Settings  : !BAUD! baud, parity !PAR!, !DATA! data bits, !STOP! stop bits
echo   Source    : !SRC!
if "!BAUD!!PAR!!DATA!!STOP!"=="!INIBAUD!!INIPAR!!INIDATA!!INISTOP!" (echo   Status    : MATCHES PROBETON.INI) else (echo   Status    : DIFFERENT from PROBETON.INI - not recommended)
echo   Production port COM!PRODPORT! is BLOCKED - this tool never opens it.
echo.
echo     1 = Start capture
echo     2 = Show COM ports on this PC
echo     3 = Change serial settings
echo     4 = Rebuild the tool from SerialTap.cs
echo     5 = Read the instructions
echo     0 = Exit
echo.
call :ASK CH 0 5 "Choose a number: "
if "!CH!"=="0" goto END
if "!CH!"=="1" goto START
if "!CH!"=="2" goto SHOWPORTS
if "!CH!"=="3" goto SETTINGS
if "!CH!"=="4" goto REBUILD
if "!CH!"=="5" goto HELP
goto MAIN

:SHOWPORTS
echo.
call :NEEDEXE || goto MAIN
"!EXE!" --list
echo.
pause
goto MAIN

:REBUILD
call Build-SerialTap.bat
pause
goto MAIN

:HELP
if exist README_XP.txt (type README_XP.txt) else (echo README_XP.txt is missing.)
echo.
pause
goto MAIN

:SETTINGS
cls
echo   Change serial settings (use the same values as the legacy program)
echo.
echo   Baud rate:   1=1200  2=2400  3=4800  4=9600  5=19200  6=38400  7=57600  8=115200
call :ASK X 1 8 "Baud rate number: "
set "B1=1200"
set "B2=2400"
set "B3=4800"
set "B4=9600"
set "B5=19200"
set "B6=38400"
set "B7=57600"
set "B8=115200"
set "NEWBAUD=!B%X%!"
echo.
echo   Parity:      1=None  2=Even  3=Odd
call :ASK X 1 3 "Parity number: "
if "!X!"=="1" set "NEWPAR=N"
if "!X!"=="2" set "NEWPAR=E"
if "!X!"=="3" set "NEWPAR=O"
echo.
echo   Data bits:   1=7  2=8
call :ASK X 1 2 "Data bits number: "
if "!X!"=="1" set "NEWDATA=7"
if "!X!"=="2" set "NEWDATA=8"
echo.
echo   Stop bits:   1=1  2=2
call :ASK X 1 2 "Stop bits number: "
set "NEWSTOP=!X!"
echo.
echo   New settings: !NEWBAUD! baud, parity !NEWPAR!, !NEWDATA! data bits, !NEWSTOP! stop bits
echo     1 = Keep these     2 = Go back to the PROBETON.INI values     0 = Cancel
call :ASK X 0 2 "Choose a number: "
if "!X!"=="1" (set "BAUD=!NEWBAUD!" & set "PAR=!NEWPAR!" & set "DATA=!NEWDATA!" & set "STOP=!NEWSTOP!" & set "SRC=changed by you in this window")
if "!X!"=="2" (set "BAUD=!INIBAUD!" & set "PAR=!INIPAR!" & set "DATA=!INIDATA!" & set "STOP=!INISTOP!" & set "SRC=PROBETON.INI [OMRON]")
goto MAIN

:START
call :NEEDEXE || goto MAIN
if not exist "%WINDIR%\Microsoft.NET\Framework\v4.0.30319\mscorlib.dll" if /i "!EXE!"=="bin\ProbetonSerialTap.exe" (
  echo.
  echo .NET Framework 4.0 is not installed on this PC. Install it first ^(it supports Windows XP SP3^), then try again.
  pause
  goto MAIN
)
if not "!BAUD!!PAR!!DATA!!STOP!"=="!INIBAUD!!INIPAR!!INIDATA!!INISTOP!" (
  echo.
  echo WARNING: these settings differ from PROBETON.INI. A wrong setting records garbage.
  echo     1 = Continue anyway     0 = Back
  call :ASK X 0 1 "Choose a number: "
  if "!X!"=="0" goto MAIN
)
rem ---- numbered list of the ports on this PC
set "N=0"
"!EXE!" --list > "%TEMP%\ptap_ports.txt"
for /f "usebackq skip=1 tokens=1" %%P in ("%TEMP%\ptap_ports.txt") do (
  set /a N+=1
  set "PORT!N!=%%P"
)
del "%TEMP%\ptap_ports.txt" >nul 2>&1
echo.
if "!N!"=="0" (
  echo No COM ports were found on this PC. Plug in the USB-serial adapters / enable the ports, then try again.
  pause
  goto MAIN
)
echo   COM ports on this PC:
for /l %%I in (1,1,!N!) do (
  if /i "!PORT%%I!"=="COM!PRODPORT!" (echo     %%I = !PORT%%I!   ^(Probeton production port - BLOCKED^)) else (echo     %%I = !PORT%%I!)
)
echo     0 = none
echo.
:PICKA
call :ASK PA 0 !N! "Number of the port wired to the PC-TO-PLC line (0 = none): "
set "PANAME="
if not "!PA!"=="0" for %%X in (!PA!) do set "PANAME=!PORT%%X!"
if /i "!PANAME!"=="COM!PRODPORT!" (echo   That is the Probeton production port - choose another number. & goto PICKA)
:PICKB
call :ASK PB 0 !N! "Number of the port wired to the PLC-TO-PC line (0 = none): "
set "PBNAME="
if not "!PB!"=="0" for %%X in (!PB!) do set "PBNAME=!PORT%%X!"
if /i "!PBNAME!"=="COM!PRODPORT!" (echo   That is the Probeton production port - choose another number. & goto PICKB)
if not "!PB!"=="0" if "!PB!"=="!PA!" (echo   Choose a different port from the first one. & goto PICKB)
if "!PA!!PB!"=="00" (
  echo   You must choose at least one port.
  goto PICKA
)
set "ARGS=--baud !BAUD! --parity !PAR! --data !DATA! --stop !STOP! --out "%~dp0captures""
if defined INI set "ARGS=!ARGS! --ini "!INI!""
if defined PANAME set "ARGS=!ARGS! --a !PANAME!"
if defined PBNAME set "ARGS=!ARGS! --b !PBNAME!"
echo.
echo   PC-to-PLC  port : !PANAME!
echo   PLC-to-PC  port : !PBNAME!
echo   Settings        : !BAUD!,!PAR!,!DATA!,!STOP!
echo   Connect RX pins only. Never connect the TX pin of the monitor port.
echo     1 = Start now     0 = Cancel
call :ASK X 0 1 "Choose a number: "
if "!X!"=="0" goto MAIN
echo.
echo Capturing. Press Q in this window to stop. Files go to: %~dp0captures
"!EXE!" !ARGS!
set "RC=!ERRORLEVEL!"
echo.
if "!RC!"=="0" (echo Finished OK. The capture file is in the captures folder.) else (echo The tool stopped with code !RC! - read the ERROR line above. Nothing was sent to the PLC.)
pause
goto MAIN

:END
endlocal
exit /b 0

rem ---------------------------------------------------------------------------------------------
:NEEDEXE
if exist "!EXE!" exit /b 0
echo The tool is not built yet. Building it now...
call Build-SerialTap.bat
if exist "!EXE!" exit /b 0
echo Could not build the tool.
pause
exit /b 1

:ASK
rem %1 = variable, %2 = min, %3 = max, %4 = prompt. Accepts only whole numbers of 1-3 digits inside the range.
set "TRIES=0"
:ASKAGAIN
set "ANS="
set /p ANS=%~4
set "ANS=!ANS:"=!"
echo !ANS!| findstr /r /x "[0-9] [0-9][0-9] [0-9][0-9][0-9]" >nul
if errorlevel 1 goto ASKBAD
if !ANS! LSS %2 goto ASKBAD
if !ANS! GTR %3 goto ASKBAD
set "%~1=!ANS!"
exit /b 0
:ASKBAD
echo   Not valid. Type a number from %2 to %3 and press Enter.
set /a TRIES+=1
if !TRIES! GTR 20 (echo Too many invalid entries - closing.& exit 1)
goto ASKAGAIN
