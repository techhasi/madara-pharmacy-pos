# Removes the service and firewall rule. The database, key and backups are kept. NOT YET RUN.
$ErrorActionPreference = 'Stop'
$service = Get-Service MadaraPOS -ErrorAction SilentlyContinue
if ($service) {
    if ($service.Status -ne 'Stopped') { Stop-Service MadaraPOS }
    sc.exe delete MadaraPOS | Out-Null
}
netsh advfirewall firewall delete rule name="Madara POS" | Out-Null
Write-Host "Removed. Data is still in $env:ProgramData\MadaraPOS"
