@echo off
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
  echo .NET 8 SDK not found. Install it from https://dotnet.microsoft.com/download/dotnet/8.0 then run this file again.
  pause
  exit /b 1
)
if not exist "assets\caretaker.glb" (
  echo Models not found. Run Start_Generate_Assets.bat first.
  pause
  exit /b 1
)
dotnet run -c Release
pause
