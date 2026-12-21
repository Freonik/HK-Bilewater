@echo off
rem ============================================================================================
rem  Bilewater level pack extractor for Windows.
rem  Creates a Python virtual environment next to this file (.venv), installs the requirements,
rem  finds Hollow Knight: Silksong automatically (Steam) and writes the pack to "%~dp0pack".
rem  Extra arguments are passed to bw_extract.py, e.g.:
rem     extract.bat --silksong "D:\SteamLibrary\steamapps\common\Hollow Knight Silksong"
rem     extract.bat --scenes Shadow_01,Shadow_18 --no-audio
rem     extract.bat --self-check
rem  Keep this file ASCII-only with CRLF line endings (cmd.exe reads it in the OEM code page).
rem ============================================================================================
setlocal EnableExtensions DisableDelayedExpansion
rem pushd (not cd) also works when the folder is on a network share (UNC path)
pushd "%~dp0" || (echo [Bilewater] Cannot enter "%~dp0". & goto :fail)
rem Never crash on characters the console code page cannot show (Czech user names in paths)
set "PYTHONIOENCODING=:backslashreplace"
set "PIP_DISABLE_PIP_VERSION_CHECK=1"

set "PY="
for %%V in (3.13 3.12 3.11 3.10 3.14) do (
  if not defined PY (
    py -%%V -c "import sys" >nul 2>nul && set "PY=py -%%V"
  )
)
if not defined PY (
  py -3 -c "import sys; sys.exit(0 if sys.version_info[:2] >= (3,10) else 1)" >nul 2>nul && set "PY=py -3"
)
if not defined PY (
  python -c "import sys; sys.exit(0 if sys.version_info[:2] >= (3,10) else 1)" >nul 2>nul && set "PY=python"
)
if not defined PY (
  echo [Bilewater] Python 3.10 or newer was not found.
  echo             Install it from https://www.python.org/downloads/ ^(tick "Add python.exe to PATH"^) and run this again.
  echo             ^(The "python" command that opens the Microsoft Store does not count.^)
  goto :fail
)
echo [Bilewater] Using %PY%
rem UnityPy and its decoders ship prebuilt Windows packages only for Python 3.10 - 3.14.
rem A newer Python would try to compile them and fail without Visual C++ Build Tools.
%PY% -c "import sys; sys.exit(0 if sys.version_info[:2] <= (3,14) else 1)" >nul 2>nul
if errorlevel 1 (
  echo [Bilewater] Your Python is too new for the extractor ^(only 3.10 - 3.14 are supported^).
  echo             Install Python 3.13 from https://www.python.org/downloads/windows/
  echo             ^("Windows installer 64-bit", tick "Add python.exe to PATH"^). You can keep the newer one,
  echo             this script picks 3.13 automatically. Then run extract.bat again.
  goto :fail
)

set "VENV=%~dp0.venv"
set "VPY=%~dp0.venv\Scripts\python.exe"
rem A venv whose Python was uninstalled or upgraded is broken: rebuild it
if exist "%VPY%" (
  "%VPY%" -c "import sys; sys.exit(0 if sys.version_info[:2] <= (3,14) else 1)" >nul 2>nul || (
    echo [Bilewater] The virtual environment is broken or uses an unsupported Python - recreating it...
    rmdir /s /q "%VENV%"
  )
)
if not exist "%VPY%" (
  echo [Bilewater] Creating virtual environment...
  %PY% -m venv "%VENV%"
  if errorlevel 1 (
    echo [Bilewater] Could not create "%VENV%".
    echo             Put this folder somewhere writable ^(not inside Program Files^), e.g. C:\BW
    goto :fail
  )
)

rem Install the requirements only when they changed since the last successful install (works offline afterwards)
set "STAMP=%VENV%\bw_requirements.txt"
set "NEED=1"
if exist "%STAMP%" (
  fc /b "%~dp0requirements.txt" "%STAMP%" >nul 2>nul && "%VPY%" -c "import UnityPy" >nul 2>nul && set "NEED="
)
if defined NEED (
  echo [Bilewater] Installing requirements ^(first run only, needs internet, takes a while^)...
  "%VPY%" -m pip install -q --upgrade pip >nul 2>nul
  "%VPY%" -m pip install -q -r "%~dp0requirements.txt"
  if errorlevel 1 goto :pipfail
  "%VPY%" -m pip install -q -r "%~dp0requirements-optional.txt" || echo [Bilewater] Optional TypeTreeGeneratorAPI could not be installed - continuing without it.
  copy /y "%~dp0requirements.txt" "%STAMP%" >nul
)

echo [Bilewater] Extracting...
"%VPY%" "%~dp0bw_extract.py" --out "%~dp0pack" %*
set "RC=%ERRORLEVEL%"
echo.
if not "%RC%"=="0" goto :errors
if exist "%~dp0pack\pack.json" (
  echo [Bilewater] Done. Copy the folder "%~dp0pack" to
  echo             ^<Hollow Knight^>\hollow_knight_Data\Managed\Mods\Bilewater\pack
) else (
  echo [Bilewater] Done. See "%~dp0pack\extract_log.txt" and "%~dp0pack\self_check.txt".
)
goto :end

:errors
echo [Bilewater] Finished with errors ^(code %RC%^). See "%~dp0pack\extract_log.txt".
if exist "%~dp0pack\pack.json" echo             A pack was written anyway; the log says which rooms or checks failed.
goto :end

:pipfail
echo [Bilewater] Installing the requirements failed. Common causes:
echo             - no internet connection, or a proxy/firewall blocks pypi.org
echo             - the folder path is too long: move this folder to e.g. C:\BW and run it again
echo             - an unsupported Python version: install Python 3.13 from python.org
goto :fail

:fail
echo [Bilewater] Setup failed.
set "RC=1"

:end
popd
pause
exit /b %RC%
