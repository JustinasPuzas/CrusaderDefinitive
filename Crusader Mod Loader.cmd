@echo off
setlocal
pushd "%~dp0"
py -3 -B "ModLoader\app.py" %*
if errorlevel 1 pause
popd
