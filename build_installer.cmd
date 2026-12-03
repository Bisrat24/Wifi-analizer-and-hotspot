@echo off
setlocal
cd /d "%~dp0"

echo [1/2] Publishing standalone executable...
call "%~dp0publish.cmd"
if errorlevel 1 exit /b 1

echo [2/2] Building installer...
set "ISCC="
where ISCC.exe >nul 2>&1
if not errorlevel 1 set "ISCC=ISCC.exe"
if not defined ISCC if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if not defined ISCC if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if not defined ISCC if exist "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if not defined ISCC (
    echo [ERROR] Inno Setup 6 was not found. Install it from https://jrsoftware.org/isinfo.php
    exit /b 1
)

"%ISCC%" "%~dp0installer\WifiAnalyzerHotspot.iss"
if errorlevel 1 (
    echo [ERROR] Installer compilation failed!
    exit /b 1
)

set "APP_VER="
for /f "tokens=3 delims= " %%V in ('findstr /b /c:"#define AppVersion " "%~dp0installer\WifiAnalyzerHotspot.iss"') do set "APP_VER=%%~V"

echo.
echo ========================================================
echo   Installer: %~dp0WifiAnalyzerHotspotSetup_%APP_VER%.exe
echo ========================================================
exit /b 0
