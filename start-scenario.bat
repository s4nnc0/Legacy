@echo off
rem Builds and starts the server with scenario.json.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0server.ps1" -Action Start -Config scenario.json
pause
