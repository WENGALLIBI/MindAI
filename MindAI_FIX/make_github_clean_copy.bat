@echo off
setlocal EnableExtensions

REM Source folder = this project folder. The dot removes the trailing backslash.
set "SRC=%~dp0."

REM Output folder will be created near the project folder.
for %%I in ("%~dp0..") do set "PARENT=%%~fI"
set "OUT=%PARENT%\MindAI_GitHub_CLEAN"

echo Creating clean GitHub copy...
echo Source: %SRC%
echo Output: %OUT%
echo.

if exist "%OUT%" rmdir /s /q "%OUT%"
mkdir "%OUT%" >nul 2>nul

robocopy "%SRC%" "%OUT%" /E ^
  /XD bin obj .vs .git Installer publish Backups ^
  /XF google_oauth.json mindai_config.json client_secret*.json *.mdf *.ldf *.bak *.db *.sqlite *.log *.exe *.msi

set "RC=%ERRORLEVEL%"
if %RC% GEQ 8 (
  echo.
  echo ERROR: Robocopy failed. Code: %RC%
  pause
  exit /b %RC%
)

echo.
echo Running security check inside clean copy...
powershell -NoProfile -ExecutionPolicy Bypass -Command "Set-Location -LiteralPath '%OUT%'; & '%OUT%\security_check_before_github.ps1'"
set "CHECK=%ERRORLEVEL%"
if %CHECK% NEQ 0 (
  echo.
  echo SECURITY CHECK FAILED. Do not upload until it is fixed.
  pause
  exit /b %CHECK%
)

echo.
echo Clean GitHub copy created:
echo %OUT%
echo.
echo Upload this folder to GitHub, not the original project folder.
pause
