@echo off
setlocal
if not exist "%~dp0Game.exe" (
    echo Copy WebLobby.cmd and the Web folder next to the exported Game.exe.
    pause
    exit /b 1
)
start "" "%~dp0Game.exe" --net-web-lobby
