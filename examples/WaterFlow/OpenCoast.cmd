@echo off
setlocal
chcp 65001 >nul
call "%~dp0..\..\启动.cmd" --rust "%~dp0Coast.cgs"
if errorlevel 1 pause
