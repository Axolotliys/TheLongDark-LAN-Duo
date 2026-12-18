@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1" -RepairOnly %*
if errorlevel 1 echo Installation failed. Check the message above.
pause
