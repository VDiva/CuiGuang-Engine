@echo off
setlocal DisableDelayedExpansion
cd /d "%~dp0.." || exit /b 1
set "PSModulePath="
set "tool=build\CuiGuang-Toolbox-win-x64\CuiGuang.Toolbox.exe"
if not exist "%tool%" (
  powershell.exe -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0CuiGuang.Toolbox\Publish.ps1"
  if errorlevel 1 (
    pause
    exit /b 1
  )
)
start "" "%tool%"
