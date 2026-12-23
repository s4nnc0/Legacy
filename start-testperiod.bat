@echo off
rem Builds and starts the server with server.json.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0server.ps1" -Action Start -Config server.json
pause
