@echo off
rem ValuPro - make the .pfx certificate file a valuer uploads under My signature (DSC).
rem Double-click this file. It runs create-dsc-pfx.ps1 from the same folder; nothing is installed.
setlocal
set "SCRIPT=%~dp0create-dsc-pfx.ps1"
if not exist "%SCRIPT%" (
  echo create-dsc-pfx.ps1 is missing. Keep it in the same folder as this .bat file.
  pause
  exit /b 1
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%" %*
set "CODE=%ERRORLEVEL%"
echo.
pause
exit /b %CODE%
