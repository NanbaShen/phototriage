@echo off
powershell -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0PhotoTriage.ps1"
if errorlevel 1 pause
