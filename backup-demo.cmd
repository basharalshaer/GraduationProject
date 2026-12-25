@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\backup-demo.ps1" %*
pause
