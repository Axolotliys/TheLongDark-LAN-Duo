@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1" -RepairOnly %*
set "installExit=%errorlevel%"
if not "%installExit%"=="0" echo Installation failed. Check the message above.
pause
exit /b %installExit%
