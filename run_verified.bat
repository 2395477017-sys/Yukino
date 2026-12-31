@echo off
cd /d "%~dp0"
if exist "Yukino\bin\Debug\net8.0-windows\Yukino.exe" (
  start "" "Yukino\bin\Debug\net8.0-windows\Yukino.exe"
) else (
  call build_run.bat
)
