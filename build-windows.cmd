@echo off
setlocal EnableExtensions
rem ============================================================================
rem  LabelForge - Windows desktop test build (simulated M511 printer)
rem  Double-click to run. Installs what is missing, builds, then starts the app.
rem  Everything is also written to build-windows.log (Claude reads it).
rem ============================================================================
cd /d "%~dp0"
set LOG=%~dp0build-windows.log
set TFM=net9.0-windows10.0.19041.0

rem Workload installs need admin rights: re-launch elevated (Windows shows a UAC prompt).
net session >nul 2>&1
if errorlevel 1 (
  echo Asking for administrator rights to install the .NET MAUI workload...
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)

echo LabelForge Windows build - %DATE% %TIME% > "%LOG%"
call :step "Windows version" cmd /c ver
call :step "Existing .NET SDKs" dotnet --list-sdks

dotnet --list-sdks 2>nul | findstr /b "9." >nul
if errorlevel 1 (
  call :step "Installing .NET 9 SDK with winget" winget install --id Microsoft.DotNet.SDK.9 -e --silent --accept-source-agreements --accept-package-agreements
  set "PATH=%ProgramFiles%\dotnet;%PATH%"
)
call :step ".NET SDKs now" dotnet --list-sdks
call :step "Installing/updating the MAUI Windows workload" dotnet workload install maui-windows
call :step "Installed workloads" dotnet workload list

call :step "Core tests" dotnet run --project tests\LabelForge.Core.Tests
rem MSBuild reads environment variables as properties (batch arguments can't contain "=").
set LabelForgeTarget=windows
call :step "Building the app for Windows" dotnet build src\LabelForge.App -f %TFM% -c Debug
if not "%LASTRC%"=="0" (
  echo.
  echo BUILD FAILED - see build-windows.log. Tell Claude it's done.
  >>"%LOG%" echo RESULT: BUILD FAILED
  pause
  exit /b 1
)

>>"%LOG%" echo RESULT: BUILD OK
for /r "src\LabelForge.App\bin\Debug\%TFM%" %%F in (LabelForge.App.exe) do if exist "%%F" set APP=%%F
>>"%LOG%" echo App: %APP%
echo.
echo Build OK. Starting LabelForge...
if defined APP (start "" "%APP%") else (>>"%LOG%" echo Could not find LabelForge.App.exe)
echo You can close this window. Tell Claude it's done.
pause
exit /b 0

:step
rem %1 = title, rest = command. Shows output and appends it to the log.
set "TITLE=%~1"
shift
set "CMD="
:collect
if "%~1"=="" goto run
set "CMD=%CMD% %1"
shift
goto collect
:run
echo.
echo === %TITLE% ===
>>"%LOG%" echo.
>>"%LOG%" echo === %TITLE% ===
>>"%LOG%" echo ^> %CMD%
powershell -NoProfile -Command "& { %CMD% 2>&1 | ForEach-Object { $l = \"$_\"; Write-Host $l; Add-Content -LiteralPath '%LOG%' -Value $l }; exit $LASTEXITCODE }"
set LASTRC=%ERRORLEVEL%
>>"%LOG%" echo [exit code %LASTRC%]
exit /b 0
