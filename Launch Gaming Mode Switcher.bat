@echo off
setlocal
set EXE="%~dp0bin\Release\net10.0-windows\GamingModeSwitcher.exe"
if not exist %EXE% (
    echo Building GamingModeSwitcher Release binary...
    dotnet build "%~dp0GamingModeSwitcher.csproj" -c Release
)
start "" %EXE% %*
