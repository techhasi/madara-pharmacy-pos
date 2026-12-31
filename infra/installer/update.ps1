# Updates the service on the MAIN PC, with rollback. Run from an administrator PowerShell while nobody is selling.
# NOT YET RUN on any machine. Read docs\runbooks\update.md first.
#
#   .\update.ps1 -Source C:\MadaraBuild\Service
#
# Stops the service, copies the database aside, puts the new build in its own folder, upgrades the database,
# points the service at the new folder and checks GET /healthz. Any failure after the stop puts back the
# previous folder and database.
param(
    [Parameter(Mandatory = $true)][string]$Source,
    [string]$VersionsDir = "$env:ProgramFiles\MadaraPOS\versions",
    [string]$DataDir     = "$env:ProgramData\MadaraPOS"
)
$ErrorActionPreference = 'Stop'

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole('Administrators')) { throw 'Run as administrator.' }
if (-not (Test-Path (Join-Path $Source 'MadaraService.exe'))) { throw "MadaraService.exe not found in $Source" }
if (-not (Test-Path (Join-Path $DataDir 'madara.db'))) { throw "No database in $DataDir" }

$service = Get-WmiObject Win32_Service -Filter "Name='MadaraPOS'"
if (-not $service) { throw 'The MadaraPOS service is not installed. Use Install-MadaraService.ps1.' }
$oldPath = $service.PathName
if ($oldPath -notmatch '^\s*(?:"[^"]+"|\S+)(.*)$') { throw "Cannot read the service path: $oldPath" }
$arguments = $Matches[1]
$port = 5100
if ($arguments -match '--host\s+https?://[^\s:]+:(\d+)') { $port = $Matches[1] }

function Set-ServicePath($path) {
    # WMI calls that PowerShell 2.0 (Windows 7) also has; only PathName is set, the rest is left as it is
    $svc = Get-WmiObject Win32_Service -Filter "Name='MadaraPOS'"
    $in = $svc.psbase.GetMethodParameters('Change')
    $in['PathName'] = $path
    $result = $svc.psbase.InvokeMethod('Change', $in, $null)
    if ($result.ReturnValue -ne 0) { throw "Could not change the service path (code $($result.ReturnValue))" }
}
function Stop-Pos {
    Stop-Service MadaraPOS
    (Get-Service MadaraPOS).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
}
function Test-Healthz {
    try {
        $request = [Net.WebRequest]::Create("http://localhost:$port/healthz")
        $request.Timeout = 5000
        $response = $request.GetResponse()
        try { return [int]$response.StatusCode -eq 200 } finally { $response.Close() }
    }
    catch { return $false }
}
function Start-PosAndCheck {
    Start-Service MadaraPOS
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Seconds 2
        if ((Get-Service MadaraPOS).Status -ne 'Running') { continue }
        if (Test-Healthz) { return }
    }
    throw "The service does not answer http://localhost:$port/healthz"
}

# copy first, so the shop is stopped for as short a time as possible
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$newDir = Join-Path $VersionsDir $stamp
New-Item -ItemType Directory -Force $newDir | Out-Null
Copy-Item (Join-Path $Source '*') $newDir -Recurse -Force

$copyDir = Join-Path $DataDir "pre-update\$stamp"
$parts = 'madara.db', 'madara.db-wal', 'madara.db-shm'
try {
    Stop-Pos
    New-Item -ItemType Directory -Force $copyDir | Out-Null
    foreach ($part in $parts) {
        $file = Join-Path $DataDir $part
        if (Test-Path $file) { Copy-Item $file $copyDir }
    }
}
catch {
    Start-Service MadaraPOS
    throw "Nothing was changed; the database could not be copied: $_"
}

try {
    $previous = $env:MADARA_DATA
    try {
        $env:MADARA_DATA = $DataDir
        & (Join-Path $newDir 'MadaraService.exe') --migrate
        if ($LASTEXITCODE -ne 0) { throw "--migrate failed with exit code $LASTEXITCODE" }
    }
    finally { $env:MADARA_DATA = $previous }

    Set-ServicePath "`"$newDir\MadaraService.exe`"$arguments"
    Start-PosAndCheck
}
catch {
    $why = $_
    Write-Warning "Update failed: $why"
    Write-Warning 'Rolling back to the previous version and database.'
    try {
        Stop-Pos
        foreach ($part in $parts) {
            $file = Join-Path $DataDir $part
            if (Test-Path $file) { Remove-Item $file -Force }
            $copy = Join-Path $copyDir $part
            if (Test-Path $copy) { Copy-Item $copy $file }
        }
        Set-ServicePath $oldPath
        Start-PosAndCheck
    }
    catch {
        throw "ROLLBACK FAILED: $_  Previous program: $oldPath  Database copy: $copyDir  Follow docs\runbooks\update.md."
    }
    throw "Update failed and was rolled back; the old version is running again. Reason: $why"
}

Write-Host "Updated. Service runs from $newDir"
Write-Host "Previous program: $oldPath"
Write-Host "Database as it was before: $copyDir"
Write-Host 'Now log in on one counter, open a screen or two, then update the clients (update-client.ps1).'
