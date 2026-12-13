@echo off
chcp 65001 >nul
setlocal enabledelayedexpansion
title FTPSys Pro: Build, Test and Package Installer

echo ====================================================
echo   FTPSys Pro: Build, Test and Package Installer
echo ====================================================
echo.

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
if %ERRORLEVEL% NEQ 0 (
    echo.
    echo [ERROR] Build hoac dong goi that bai (Ma loi: %ERRORLEVEL%).
    pause
    exit /b %ERRORLEVEL%
)

echo.
echo [THANH CONG] Da build, kiem thu va dong goi bo cai dat!
pause
