# Installs the Madara POS service on the MAIN PC (to upgrade, use update.ps1). Run from an administrator PowerShell.
# NOT YET RUN on any machine. Try it on a spare PC (and on Windows 7, see docs\windows7.md) before the shop's PC.
#
#   .\Install-MadaraService.ps1 -Source C:\MadaraBuild\Service
param(
    [Parameter(Mandatory = $true)][string]$Source,
    [string]$InstallDir = "$env:ProgramFiles\MadaraPOS\Service",
    [string]$DataDir    = "$env:ProgramData\MadaraPOS",
    [int]$Port = 5100
)
$ErrorActionPreference = 'Stop'
function Assert-Ok($what) { if ($LASTEXITCODE -ne 0) { throw "$what failed with exit code $LASTEXITCODE" } }

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole('Administrators')) { throw 'Run as administrator.' }
$release = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue).Release
if ($release -lt 528040) { throw '.NET Framework 4.8 is required. Install it first.' }
if (-not (Test-Path (Join-Path $Source 'MadaraService.exe'))) { throw "MadaraService.exe not found in $Source" }

$service = Get-Service MadaraPOS -ErrorAction SilentlyContinue
if ($service -and $service.Status -ne 'Stopped') { Stop-Service MadaraPOS }

New-Item -ItemType Directory -Force $InstallDir, $DataDir | Out-Null
Copy-Item (Join-Path $Source '*') $InstallDir -Recurse -Force

# The database, data key and backups: SYSTEM and Administrators only (well-known SIDs work in any language).
icacls $DataDir /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
Assert-Ok 'Setting data folder permissions'

$bin = "`"$InstallDir\MadaraService.exe`" --host http://+:$Port/"
if (-not $service) {
    New-Service -Name MadaraPOS -DisplayName 'Madara Pharmacy POS' -BinaryPathName $bin -StartupType Automatic | Out-Null
}
sc.exe failure MadaraPOS reset= 86400 actions= restart/5000/restart/5000/restart/60000 | Out-Null
Assert-Ok 'Setting restart on failure'

netsh advfirewall firewall delete rule name="Madara POS" | Out-Null
netsh advfirewall firewall add rule name="Madara POS" dir=in action=allow protocol=TCP localport=$Port remoteip=localsubnet | Out-Null
Assert-Ok 'Adding firewall rule'

Start-Service MadaraPOS
Write-Host "Service started. First install only: run `"$InstallDir\MadaraService.exe`" --bootstrap <username> <pin>"
Write-Host "Counter PCs use http://$($env:COMPUTERNAME):$Port"
