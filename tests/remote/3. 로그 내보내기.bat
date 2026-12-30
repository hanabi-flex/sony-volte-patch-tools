@echo off
rem Collects masked logs into one zip in this folder. Nothing is sent over the network.
if not exist "%~dp0tools\export-logs.ps1" (
    echo Extract the whole zip first, then run this file again.
    echo.
    pause
    exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\export-logs.ps1"
echo.
pause
