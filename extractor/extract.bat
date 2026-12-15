@echo off
rem ============================================================================================
rem  Bilewater level pack extractor for Windows.
rem  Creates a Python virtual environment next to this file (.venv), installs the requirements,
rem  finds Hollow Knight: Silksong automatically (Steam) and writes the pack to "%~dp0pack".
rem  Extra arguments are passed to bw_extract.py, e.g.:
rem     extract.bat --silksong "D:\SteamLibrary\steamapps\common\Hollow Knight Silksong"
rem     extract.bat --scenes Shadow_01,Shadow_18 --no-audio
rem ============================================================================================
setlocal EnableExtensions
cd /d "%~dp0"

set "PY="
for %%V in (3.13 3.12 3.11 3.10 3.14) do (
  if not defined PY (
    py -%%V -c "import sys" >nul 2>nul && set "PY=py -%%V"
  )
)
if not defined PY (
  python -c "import sys; sys.exit(0 if (3,10) <= sys.version_info[:2] else 1)" >nul 2>nul && set "PY=python"
)
if not defined PY (
  echo [Bilewater] Python 3.10 or newer was not found.
  echo             Install it from https://www.python.org/downloads/ ^(tick "Add python.exe to PATH"^) and run this again.
  goto :fail
)
echo [Bilewater] Using %PY%

if not exist "%~dp0.venv\Scripts\python.exe" (
  echo [Bilewater] Creating virtual environment...
  %PY% -m venv "%~dp0.venv" || goto :fail
)
set "VPY=%~dp0.venv\Scripts\python.exe"

echo [Bilewater] Installing requirements ^(first run only takes a while^)...
"%VPY%" -m pip install --disable-pip-version-check -q --upgrade pip >nul 2>nul
"%VPY%" -m pip install --disable-pip-version-check -q -r "%~dp0requirements.txt" || goto :fail
"%VPY%" -m pip install --disable-pip-version-check -q -r "%~dp0requirements-optional.txt" || echo [Bilewater] Optional TypeTreeGeneratorAPI could not be installed - continuing without it.

echo [Bilewater] Extracting...
"%VPY%" "%~dp0bw_extract.py" --out "%~dp0pack" %*
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
  echo [Bilewater] Done. Copy the folder "%~dp0pack" to
  echo             ^<Hollow Knight^>\hollow_knight_Data\Managed\Mods\Bilewater\pack
) else (
  echo [Bilewater] Finished with errors ^(code %RC%^). See "%~dp0pack\extract_log.txt".
)
pause
exit /b %RC%

:fail
echo [Bilewater] Setup failed.
pause
exit /b 1
