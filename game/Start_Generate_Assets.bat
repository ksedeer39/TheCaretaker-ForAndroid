@echo off
setlocal EnableExtensions
cd /d "%~dp0"
set "BLENDER="

if defined BLENDER_PATH if exist "%BLENDER_PATH%" set "BLENDER=%BLENDER_PATH%"

if not defined BLENDER (
  for /f "delims=" %%P in ('where blender.exe 2^>nul') do if not defined BLENDER set "BLENDER=%%P"
)
if not defined BLENDER (
  for /d %%D in ("C:\Program Files\Blender Foundation\Blender*") do if exist "%%D\blender.exe" set "BLENDER=%%D\blender.exe"
)
if not defined BLENDER (
  for /d %%D in ("C:\Program Files (x86)\Blender Foundation\Blender*") do if exist "%%D\blender.exe" set "BLENDER=%%D\blender.exe"
)
if not defined BLENDER (
  for /d %%D in ("C:\Program Files (x86)\Steam\steamapps\common\Blender*") do if exist "%%D\blender.exe" set "BLENDER=%%D\blender.exe"
)
if not defined BLENDER (
  for /d %%D in ("%LOCALAPPDATA%\Programs\Blender Foundation\Blender*") do if exist "%%D\blender.exe" set "BLENDER=%%D\blender.exe"
)

if not defined BLENDER (
  echo.
  echo Blender not found automatically.
  echo Drag blender.exe into this window and press Enter:
  set /p "BLENDER=> "
)
set "BLENDER=%BLENDER:"=%"

if not exist "%BLENDER%" (
  echo.
  echo File not found: %BLENDER%
  echo Install Blender 3.6+ from https://www.blender.org/download/ and run this file again.
  pause
  exit /b 1
)

echo.
echo Using: %BLENDER%
echo Generating assets, this takes 1-3 minutes...
echo.
"%BLENDER%" --background --python "%~dp0generate_assets.py" > "%~dp0blender_log.txt" 2>&1
if errorlevel 1 (
  echo Blender reported an error. See blender_log.txt next to this file.
) else (
  echo Done. Models are in the "assets" folder.
)
type "%~dp0blender_log.txt" | findstr /i "ГОТОВО Error Traceback"
echo.
pause
