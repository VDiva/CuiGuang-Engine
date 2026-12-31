@echo off
setlocal EnableExtensions DisableDelayedExpansion
chcp 65001 >nul
title 淬光 Studio - 打包 EXE

echo 正在打包淬光 Studio（Windows x64），请稍候...
echo 如果已打开 CuiGuang.exe，请先关闭它，以便更新文件。
echo.
if exist "%USERPROFILE%\.dotnet\dotnet.exe" set "PATH=%USERPROFILE%\.dotnet;%PATH%"
rem Let Windows PowerShell load its own modules even when started from PowerShell 7.
set "PSModulePath="
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0publish.ps1" -SingleFile
if not "%errorlevel%"=="0" goto failed
if not exist "%~dp0CuiGuang.exe" goto failed

echo.
echo 打包成功！已生成 "%~dp0CuiGuang.exe"
echo 双击该文件即可打开项目中心。
pause
exit /b 0

:failed
echo.
echo 打包失败，请查看上方的错误信息。
pause
exit /b 1
