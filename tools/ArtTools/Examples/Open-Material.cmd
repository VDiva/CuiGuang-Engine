@echo off
setlocal EnableExtensions DisableDelayedExpansion
chcp 65001 >nul
cd /d "%~dp0" || exit /b 1
start "" "%~dp0..\CuiGuang.Material.exe" "%~dp0Assets\rings.cgmat"

