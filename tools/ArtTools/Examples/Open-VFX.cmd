@echo off
setlocal EnableExtensions DisableDelayedExpansion
chcp 65001 >nul
cd /d "%~dp0" || exit /b 1
start "" "%~dp0..\CuiGuang.VFX.exe" "%~dp0Assets\星环联动.cgfx"

