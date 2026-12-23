@echo off
rem Stops the server started from this folder.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0server.ps1" -Action Stop
pause
