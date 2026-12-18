@echo off
REM NativeAOT для Android збирається лише на Linux. На Windows запускаємо збірку всередині WSL2 (Ubuntu).
REM Один раз: wsl --install -d Ubuntu  і в Ubuntu встанови dotnet-sdk-8.0, openjdk-17-jdk, Android SDK/NDK (див. README_UA.md).
cd /d "%~dp0"
where wsl >nul 2>nul
if errorlevel 1 (
  echo WSL не знайдено. Встанови WSL2 (wsl --install -d Ubuntu) або використай GitHub Actions - див. README_UA.md
  pause
  exit /b 1
)
wsl bash -lc "cd \"$(wslpath '%~dp0')\" && ./build_apk.sh %1"
pause
