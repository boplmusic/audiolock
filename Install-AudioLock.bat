@echo off
REM AudioLock installer launcher - double-click me.
setlocal
echo Installing AudioLock...
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"
if errorlevel 1 (
  echo.
  echo AudioLock installation failed. See the messages above.
  pause
  exit /b 1
)
echo.
echo AudioLock installed.
timeout /t 5 >nul
exit /b 0
