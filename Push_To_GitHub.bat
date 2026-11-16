@echo off
setlocal
cd /d D:\pimakina
where git >nul 2>&1
if errorlevel 1 ( echo Git is not installed. Install it from https://git-scm.com/download/win then run this file again. & pause & exit /b 1 )
if not exist .git git init -b main
git config user.name >nul 2>&1 || git config user.name "tahadardas"
git config user.email >nul 2>&1 || git config user.email "tahadardas@users.noreply.github.com"
git remote remove origin >nul 2>&1
git remote add origin https://github.com/tahadardas/probeton.git
git add -A
rem ---- safety: no key, password file or issuing tool may ever be staged ----
git ls-files --cached secrets ActivateTool "*.key" > "%TEMP%\pn_leak.txt"
for %%A in ("%TEMP%\pn_leak.txt") do if %%~zA GTR 0 ( echo STOP: secret files are staged: & type "%TEMP%\pn_leak.txt" & pause & exit /b 2 )
set "PW="
if exist secrets\installer_password.txt set /p PW=<secrets\installer_password.txt
break > "%TEMP%\pn_leak2.txt"
if defined PW git grep --cached -l -F -e "%PW%" > "%TEMP%\pn_leak2.txt" 2>nul
for %%A in ("%TEMP%\pn_leak2.txt") do if %%~zA GTR 0 ( echo STOP: the installer password appears in: & type "%TEMP%\pn_leak2.txt" & pause & exit /b 3 )
git commit -m "Propeton Next source (0.10.23)" -m "Co-Authored-By: Claude Fable 5.2 <noreply@anthropic.com>" -m "Claude-Session: https://claude.ai/code/session_01HsW2mjhSxZCgwHKvw3rY9y"
git branch -M main
git push -u origin main
if errorlevel 1 ( echo. & echo PUSH FAILED. If the repository already has commits, tell Claude. If it asked you to sign in, sign in and run this file again. )
echo.
git log --oneline -1
git count-objects -vH
pause
