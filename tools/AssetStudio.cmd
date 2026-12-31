@echo off
setlocal EnableExtensions DisableDelayedExpansion
chcp 65001 >nul
cd /d "%~dp0" || exit /b 1
rem In a distribution this script sits next to the classic editor.
if not exist "CuiGuang.Editor.exe" goto source
start "" "CuiGuang.Editor.exe" "%CD%\Samples\AssetStudio\AssetStudio.cgproject"
exit /b %errorlevel%

:source
cd .. || exit /b 1
"启动.cmd" "%CD%\Samples\AssetStudio\AssetStudio.cgproject"
