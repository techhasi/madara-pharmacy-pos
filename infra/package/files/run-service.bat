@echo off
rem Used by "Start Madara POS demo.bat". The window stays open only when the service fails.
"%~dp0MadaraService.exe" --host http://localhost:5100/
if errorlevel 1 if not exist "%~dp0stopping.flag" pause
exit
