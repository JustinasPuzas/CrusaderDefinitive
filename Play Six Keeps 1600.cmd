@echo off
setlocal
py -3 -B "%~dp0Mods\LargeMaps\play_wide.py" %*
if errorlevel 1 (
  pause
  exit /b 1
)
