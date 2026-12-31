@echo off
setlocal
cd /d "%~dp0"
set "sample=%~dp0Samples\AssetStudio\AssetStudio.cgproject"
if exist "CuiGuang.Editor.exe" (
    start "" "CuiGuang.Editor.exe" "%sample%"
    exit /b
)
call Run.cmd "%sample%"
