@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0EXTERNAL_WATCHDOG.ps1" %*
set "RC=%ERRORLEVEL%"
pause
exit /b %RC%

