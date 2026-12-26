@echo off
title KromNod Installer
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-KromNod.ps1"
if %ERRORLEVEL% NEQ 0 (
    echo.
    echo Installation encountered an error.
    pause
)
