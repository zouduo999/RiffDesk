@echo off
setlocal
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\install-audio.ps1" %*
if errorlevel 1 (
    echo Setup did not finish. See the message above.
    pause
    exit /b 1
)
pause
