@echo off
setlocal
cd /d "%~dp0"
if exist "%USERPROFILE%\.dotnet\dotnet.exe" set "PATH=%USERPROFILE%\.dotnet;%PATH%"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0src\CuiGuang.StudioRust\Build.ps1"
if errorlevel 1 exit /b 1
"src\CuiGuang.StudioRust\target\release\cuiguang-studio.exe" %*
exit /b %errorlevel%
