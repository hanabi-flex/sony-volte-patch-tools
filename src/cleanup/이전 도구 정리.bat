@echo off
rem Finds and removes what the old tool (sony-volte v0.1) installed. Use /list to only look.
setlocal
set "SELF=%~f0"
rem PowerShell 7 passes its own module path, which Windows PowerShell cannot use.
set "PSModulePath="
set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%~dp0cleanup-legacy.ps1" (
    echo Extract the whole zip first, then run this file again.
    goto end
)
if /i "%~1"=="/list" (
    "%PS%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0cleanup-legacy.ps1" -List
    goto end
)
rem /elevated keeps an elevated copy from starting itself again.
if /i "%~1"=="/elevated" goto run
"%SystemRoot%\System32\fltmc.exe" >nul 2>&1
if not errorlevel 1 goto run
"%PS%" -NoProfile -Command "Start-Process -FilePath $env:SystemRoot\System32\cmd.exe -ArgumentList ('/s /c {0}{0}{1}{0} /elevated{0}' -f [char]34, $env:SELF) -Verb RunAs"
if not errorlevel 1 exit /b
goto end
:run
"%PS%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0cleanup-legacy.ps1"
:end
echo.
pause
