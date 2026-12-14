@echo off
rem Builds a signed release APK on this PC (same key as the GitHub builds). Double-click to run.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\build-release.ps1"
pause
