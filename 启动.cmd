@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "input=%~f1"
cd /d "%~dp0" || exit /b 1
set "studio=build\CuiGuang-Rust-Studio-win-x64\cuiguang-studio.exe"
if exist "%USERPROFILE%\.dotnet\dotnet.exe" set "PATH=%USERPROFILE%\.dotnet;%PATH%"

if /i "%~1"=="--rust" goto select
if /i "%~1"=="--classic" goto select
if not "%~2"=="" goto fallback
if "%~1"=="" goto hub
if /i "%~1"=="--hub" goto hub
if /i "%~1"=="--new-project" goto hub
if exist "%input%\*.cgproject" goto auto
for %%E in (.cgs .cgproject .unity .prefab) do if /i "%~x1"=="%%E" goto auto

:fallback
dotnet run --project src\CuiGuang.Editor -c Release -- %*
exit /b %errorlevel%

:hub
set "input=%~1"
:auto
if exist "%studio%" goto packaged
if exist "%USERPROFILE%\.cargo\bin\cargo.exe" goto source
if defined CARGO_HOME if exist "%CARGO_HOME%\bin\cargo.exe" goto source
where cargo.exe >nul 2>nul || goto fallback
:source
set "params="
if defined input set params="%input%"
goto rust

:packaged
if defined input goto withInput
start "" "%studio%"
exit /b %errorlevel%
:withInput
"%studio%" "%input%"
exit /b %errorlevel%

:select
rem Keep the script path in argument zero and omit the mode selector.
set "mode=%~1"
set "params="
:next
shift /1
if "%~1"=="" goto selected
set params=%params% "%~1"
goto next
:selected
if /i "%mode%"=="--rust" goto rust
dotnet run --project src\CuiGuang.Editor -c Release -- %params%
exit /b %errorlevel%

:rust
set "PSModulePath="
powershell.exe -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0src\CuiGuang.StudioRust\Build.ps1"
if errorlevel 1 exit /b 1
"src\CuiGuang.StudioRust\target\release\cuiguang-studio.exe" %params%
exit /b %errorlevel%
