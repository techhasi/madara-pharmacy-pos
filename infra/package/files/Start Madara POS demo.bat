@echo off
rem Madara POS demo: sample data only. Keep this file next to the "app" folder.
setlocal
title Madara POS demo
set "HERE=%~dp0"
set "MADARA_APP=%~dp0app"
set "SERVICE=%~dp0app\service\MadaraService.exe"
set "CLIENT=%~dp0app\client\MadaraClient.exe"
set "MADARA_DATA=%~dp0demo-data"

if not exist "%SERVICE%" goto notunzipped
if not exist "%CLIENT%" goto notunzipped

set "NETREL=0"
for /f "tokens=3" %%a in ('reg query "HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" /v Release 2^>nul') do set /a NETREL=%%a
if %NETREL% LSS 528040 goto nonet

rem Is this demo's own service already running? Then only open the program again.
powershell -NoProfile -Command "$e = $env:MADARA_APP + '\service\MadaraService.exe'; if (Get-Process MadaraService -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $e }) { exit 0 } else { exit 1 }"
if not errorlevel 1 goto client

powershell -NoProfile -Command "$c = New-Object System.Net.Sockets.TcpClient; try { $c.Connect('localhost', 5100) } catch { }; if ($c.Connected) { $c.Close(); exit 1 } else { exit 0 }"
if errorlevel 1 goto busy

if exist "%MADARA_DATA%\sample-data.ok" goto service
if exist "%MADARA_DATA%\madara.db" goto halfdata
echo Making the sample data. This happens once and can take a few minutes.
echo Please do not close this window.
"%SERVICE%" --seed-demo --days 90
if errorlevel 1 goto seedfailed
echo done> "%MADARA_DATA%\sample-data.ok"

:service
echo Starting the demo service...
if exist "%HERE%app\service\stopping.flag" del "%HERE%app\service\stopping.flag"
start "Madara demo service" /min "%HERE%app\service\run-service.bat"
powershell -NoProfile -Command "$e = $env:MADARA_APP + '\service\MadaraService.exe'; for ($i = 0; $i -lt 90; $i++) { Start-Sleep -Seconds 1; $p = Get-Process MadaraService -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $e }; if (-not $p) { if ($i -ge 10) { exit 1 } else { continue } }; try { $null = (New-Object System.Net.WebClient).DownloadString('http://localhost:5100/healthz'); exit 0 } catch { } }; exit 1"
if errorlevel 1 goto nostart

:client
rem A PC that has used Madara before remembers another service address.
set "SETTINGS=%LOCALAPPDATA%\MadaraPOS\client.json"
if not exist "%SETTINGS%" goto open
findstr /i /c:"//localhost:5100" "%SETTINGS%" >nul
if not errorlevel 1 goto open
echo.
echo IMPORTANT: this PC has Madara settings for another service.
echo On the login screen, change "Service URL" to  http://localhost:5100
echo before you log in, or you will not be looking at the sample data.
echo.
pause

:open
start "" "%CLIENT%"
echo.
echo The demo is open. Log in with username  owner  and PIN  1111
echo When you have finished, run "Stop Madara POS demo.bat".
ping -n 11 127.0.0.1 >nul
exit /b 0

:notunzipped
echo The program files were not found.
echo Unzip the whole package to a folder such as C:\Madara-demo first,
echo then run this file from that folder.
goto fail

:nonet
echo This PC needs Microsoft .NET Framework 4.8. Install it, restart, and try again:
echo https://dotnet.microsoft.com/download/dotnet-framework/net48
goto fail

:busy
echo Port 5100 on this PC is already in use by another program, so the demo was not started.
echo It may be another copy of Madara POS. Close it and try again.
goto fail

:halfdata
echo The sample data in "demo-data" is not complete.
echo Run "Reset sample data.bat", then start the demo again.
goto fail

:seedfailed
echo.
echo The sample data could not be made. The reason is shown above.
echo Run "Reset sample data.bat", then try again.
goto fail

:nostart
echo.
echo The demo service did not start.
echo Look at the window "Madara demo service" on the taskbar for the reason.
echo If it says "Access is denied", close that window, then right-click
echo "Start Madara POS demo.bat" and choose "Run as administrator".
goto fail

:fail
echo.
pause
exit /b 1
