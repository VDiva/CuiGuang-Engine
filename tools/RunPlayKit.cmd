@echo off
setlocal DisableDelayedExpansion
cd /d "%~dp0.." || exit /b 1
if exist "build\CuiGuang-PlayKit-win-x64\CuiGuang.PlayKit.exe" (
    start "" "build\CuiGuang-PlayKit-win-x64\CuiGuang.PlayKit.exe" %*
    exit /b
)
if exist "%USERPROFILE%\.dotnet\dotnet.exe" set "PATH=%USERPROFILE%\.dotnet;%PATH%"
dotnet run --project extensions\CuiGuang.PlayKit -c Release -- %*
if errorlevel 1 pause
