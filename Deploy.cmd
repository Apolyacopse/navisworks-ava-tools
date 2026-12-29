@echo off
rem Double-click to build and redeploy the plugin (close Navisworks first).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Deploy.ps1" %*
pause
