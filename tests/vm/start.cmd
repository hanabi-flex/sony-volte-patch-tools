@echo off
title SONY VoLTE Patch Tools VM test
"%~dp0python\python.exe" -B -X utf8 "%~dp0vmtest.py" %*
pause
