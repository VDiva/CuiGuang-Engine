@echo off
setlocal DisableDelayedExpansion
set "input=%~f1"
cd /d "%~dp0"
rem A normal launch goes straight to the packaged Hub when available.
if not "%~2"=="" goto classic
if "%~1"=="" goto hub
if /i "%~1"=="--hub" goto hub
if /i "%~1"=="--new-project" goto hub
if exist "%input%\*.cgproject" goto preferStudio
for %%E in (.cgs .cgproject .unity .prefab) do if /i "%~x1"=="%%E" goto preferStudio
goto classic
:hub
set "input=%~1"
:preferStudio
if exist "build\CuiGuang-Rust-Studio-win-x64\cuiguang-studio.exe" goto packaged
if exist "%USERPROFILE%\.cargo\bin\cargo.exe" goto studio
where cargo.exe >nul 2>nul && goto studio
:classic
RunClassic.cmd %*
:studio
RunRustStudio.cmd "%input%"
:packaged
if defined input goto withInput
start "" "build\CuiGuang-Rust-Studio-win-x64\cuiguang-studio.exe"
exit /b %errorlevel%
:withInput
"build\CuiGuang-Rust-Studio-win-x64\cuiguang-studio.exe" "%input%"
exit /b %errorlevel%
