@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Launch-LineWatch.ps1"
set "LineWatchExit=%ERRORLEVEL%"
if not "%LineWatchExit%"=="0" pause
exit /b %LineWatchExit%
