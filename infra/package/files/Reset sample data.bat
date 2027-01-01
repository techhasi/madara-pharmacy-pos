@echo off
rem Puts the current sample data aside (nothing is deleted). The next start makes fresh sample data.
setlocal
title Reset Madara POS sample data
set "MADARA_APP=%~dp0app"
if not exist "%~dp0demo-data" goto nothing

powershell -NoProfile -Command "$e = $env:MADARA_APP + '\service\MadaraService.exe'; if (Get-Process MadaraService -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $e }) { exit 1 } else { exit 0 }"
if errorlevel 1 goto running

echo Everything you entered in the demo will be put aside and new sample data made
echo at the next start. The old folder is kept, not deleted.
set "ANSWER="
set /p "ANSWER=Reset the sample data? (Y/N) "
if /i not "%ANSWER%"=="Y" goto cancelled

set "STAMP="
for /f %%d in ('powershell -NoProfile -Command "Get-Date -Format yyyy-MM-dd_HHmmss"') do set "STAMP=%%d"
if not defined STAMP goto failed
ren "%~dp0demo-data" "demo-data-old-%STAMP%"
if errorlevel 1 goto failed
echo Done. The old data is in "demo-data-old-%STAMP%".
goto end

:nothing
echo There is no sample data yet. Just start the demo.
goto end

:running
echo The demo is still running. Run "Stop Madara POS demo.bat" first.
goto end

:cancelled
echo Nothing was changed.
goto end

:failed
echo The folder "demo-data" could not be renamed. Close any window that is using it and try again.

:end
echo.
pause
