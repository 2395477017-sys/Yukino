@echo off
cd /d "%~dp0"
dotnet build Yukino\Yukino.csproj --nologo -v q
if errorlevel 1 (
  echo BUILD FAILED - see messages above
  pause
  exit /b 1
)
start "" "Yukino\bin\Debug\net8.0-windows\Yukino.exe"