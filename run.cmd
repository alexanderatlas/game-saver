@echo off
setlocal
cd /d "%~dp0"

set DOTNET_EXE=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe
if not exist "%DOTNET_EXE%" set DOTNET_EXE=dotnet

"%DOTNET_EXE%" run --project "%~dp0src\IcarusSaveBackup\IcarusSaveBackup.csproj" -- %*
