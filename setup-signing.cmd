@echo off
rem Makes LabelForge's release signing key (once) and lists the GitHub secrets to add. Double-click to run.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\setup-signing.ps1"
pause
