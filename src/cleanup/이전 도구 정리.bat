@echo off
rem Finds and removes what the old tool (sony-volte v0.1) installed. Use /list to only look.
setlocal
set "SELF=%~f0"
if not exist "%~dp0cleanup-legacy.ps1" (
    echo Extract the whole zip first, then run this file again.
    goto end
)
if /i "%~1"=="/list" (
    "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0cleanup-legacy.ps1" -List
    goto end
)
"%SystemRoot%\System32\net.exe" session >nul 2>&1
if errorlevel 1 (
    "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "Start-Process -FilePath $env:SELF -Verb RunAs"
    exit /b
)
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0cleanup-legacy.ps1"
:end
echo.
pause
