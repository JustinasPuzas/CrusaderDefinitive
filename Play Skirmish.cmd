@echo off
setlocal
py -3 "%~dp0Mods\PlayerSkirmish\play.py" --replay "%~dp0Latest skirmish.html" --open-replay %*
if errorlevel 1 (
  pause
  exit /b 1
)
