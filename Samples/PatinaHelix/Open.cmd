@echo off
setlocal EnableExtensions DisableDelayedExpansion
chcp 65001 >nul
cd /d "%~dp0..\.." || exit /b 1
if not exist "CuiGuang.Editor.exe" goto source
start "" "CuiGuang.Editor.exe" "%~dp0PatinaHelix.cgproject"
exit /b %errorlevel%
:source
"启动.cmd" "%~dp0PatinaHelix.cgproject"
