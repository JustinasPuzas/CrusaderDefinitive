@echo off
setlocal
where pyw.exe >nul 2>nul
if errorlevel 1 goto console
start "" pyw.exe -3 -B "%~dp0ModLoader\app.py" %*
exit /b
:console
py -3 -B "%~dp0ModLoader\app.py" %*
if errorlevel 1 pause
