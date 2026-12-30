# Updates the counter program on ONE client PC from a share on the main PC. Close Madara POS first.
# NOT YET RUN on any machine.
#
#   .\update-client.ps1 -Source \\MAINPC\MadaraClient -InstallDir C:\MadaraPOS\Client
#
# The previous copy stays in <InstallDir>.previous. Login settings and printer choices are kept, as they
# live in the user's AppData, not in the program folder.
param(
    [Parameter(Mandatory = $true)][string]$Source,
    [string]$InstallDir = 'C:\MadaraPOS\Client'
)
$ErrorActionPreference = 'Stop'

if (-not (Test-Path (Join-Path $Source 'MadaraClient.exe'))) { throw "MadaraClient.exe not found in $Source" }
if (Get-Process MadaraClient -ErrorAction SilentlyContinue) { throw 'Madara POS is open on this PC. Close it and run this again.' }

$InstallDir = $InstallDir.TrimEnd('\')
$new = "$InstallDir.new"
$old = "$InstallDir.previous"

# copy completely before touching the working program: the network may drop half way
if (Test-Path $new) { Remove-Item $new -Recurse -Force }
New-Item -ItemType Directory -Force $new | Out-Null
Copy-Item (Join-Path $Source '*') $new -Recurse -Force

if (Test-Path $InstallDir) {
    if (Test-Path $old) { Remove-Item $old -Recurse -Force }
    Move-Item $InstallDir $old
}
try { Move-Item $new $InstallDir }
catch {
    if (Test-Path $old) { Move-Item $old $InstallDir }
    throw
}
Write-Host "Updated $InstallDir. To go back: delete it and rename $old."
