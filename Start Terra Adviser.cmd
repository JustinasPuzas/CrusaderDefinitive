@echo off
cd /d "%~dp0"
py -3 -B Mods\PlayerSkirmish\adviser.py %*
if errorlevel 1 pause
