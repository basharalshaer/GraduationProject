@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\restore-demo.ps1" %*
pause
