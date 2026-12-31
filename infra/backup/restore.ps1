# Restores the database on the MAIN PC from a .mbak backup. Run from an administrator PowerShell.
# Stops the service, restores, starts it again. Read docs\runbooks\restore.md first.
# On a new or reinstalled PC the restore asks "Owner PIN:".
# NOT YET RUN on any installed PC or on Windows 7.
#
#   .\restore.ps1 -BackupFile "C:\ProgramData\MadaraPOS\backups\madara-20260101-210000-000.mbak"
param(
    [Parameter(Mandatory = $true)][string]$BackupFile,
    [string]$DataDir = "$env:ProgramData\MadaraPOS"
)
$ErrorActionPreference = 'Stop'

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole('Administrators')) { throw 'Run as administrator.' }
$BackupFile = (Resolve-Path -LiteralPath $BackupFile).Path

$service = Get-WmiObject Win32_Service -Filter "Name='MadaraPOS'"
if (-not $service) { throw 'The MadaraPOS service is not installed on this PC. Install it first.' }
if ($service.PathName -notmatch '^\s*"([^"]+)"|^\s*(\S+)') { throw "Cannot read the service path: $($service.PathName)" }
$exe = "$($Matches[1])$($Matches[2])"
$port = 5100
if ($service.PathName -match '--host\s+https?://[^\s:]+:(\d+)') { $port = $Matches[1] }

Write-Host "Restore $BackupFile"
Write-Host "Everything saved after that backup will be missing afterwards. Close the counters first."
if ((Read-Host 'Type RESTORE to go on') -cne 'RESTORE') { Write-Host 'Nothing changed.'; exit 1 }

Stop-Service MadaraPOS
(Get-Service MadaraPOS).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))

$previous = $env:MADARA_DATA
try {
    $env:MADARA_DATA = $DataDir
    & $exe --restore $BackupFile
    $failed = $LASTEXITCODE -ne 0
}
finally {
    $env:MADARA_DATA = $previous
}

# a failed restore leaves the old database in place, so the shop can carry on either way
Start-Service MadaraPOS
$healthy = $false
for ($i = 0; $i -lt 30 -and -not $healthy; $i++) {
    Start-Sleep -Seconds 2
    try {
        $request = [Net.WebRequest]::Create("http://localhost:$port/healthz")
        $request.Timeout = 5000
        $response = $request.GetResponse()
        $healthy = [int]$response.StatusCode -eq 200
        $response.Close()
    } catch { }
}
if ($failed) { throw 'The restore failed (see the message above). Unless it says otherwise, the database was not replaced.' }
if (-not $healthy) { throw "Restored, but the service does not answer on port $port. See $DataDir\service.log." }
Write-Host 'Restored and running. Check the last bill number and the stock of a few items.'
