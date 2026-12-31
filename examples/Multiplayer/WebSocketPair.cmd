@echo off
setlocal
if not exist "%~dp0Game.exe" (
    echo Copy WebSocketPair.cmd next to the exported Game.exe.
    pause
    exit /b 1
)
start "" "%~dp0Game.exe" --net-mode WebSocketHost --net-local 1
