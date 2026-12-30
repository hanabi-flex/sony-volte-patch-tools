@echo off
rem Reads the phone and reboots it. It never unlocks, flashes or changes settings.
if not exist "%~dp0tools\device-test.ps1" (
    echo Extract the whole zip first, then run this file again.
    echo.
    pause
    exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\device-test.ps1"
echo.
pause
