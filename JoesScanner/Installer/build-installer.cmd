@echo off
setlocal
pwsh -NoProfile -File "%~dp0Build-Installer.ps1" %*
exit /b %errorlevel%
