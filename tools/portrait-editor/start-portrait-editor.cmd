@echo off
setlocal
title AiD - Portrait Crop Editor
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0server.ps1" %*
if errorlevel 1 pause
endlocal
