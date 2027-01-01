@echo off
rem Closes only the demo's own program and service: those started from this folder.
setlocal
title Stop Madara POS demo
set "MADARA_APP=%~dp0app"
if exist "%~dp0app\service" echo stop> "%~dp0app\service\stopping.flag"
powershell -NoProfile -Command "$mine = @(($env:MADARA_APP + '\client\MadaraClient.exe'), ($env:MADARA_APP + '\service\MadaraService.exe')); function Running { @(Get-Process MadaraClient, MadaraService -ErrorAction SilentlyContinue | Where-Object { $mine -contains $_.Path }) }; foreach ($p in Running) { Stop-Process -Id $p.Id -Force }; Start-Sleep -Seconds 2; if (Running) { exit 1 } else { exit 0 }"
if errorlevel 1 goto failed
echo The demo is stopped.
ping -n 4 127.0.0.1 >nul
exit /b 0

:failed
echo The demo could not be closed.
echo Right-click "Stop Madara POS demo.bat" and choose "Run as administrator".
echo.
pause
exit /b 1
