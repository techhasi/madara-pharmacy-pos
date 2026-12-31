<#
Starts the system with sample data, for looking round. Build first: dotnet build src\Madara.sln -c Release
Creates the sample data only when the folder has no database yet. Deletes nothing.

The sample data holds sales, stock, customers (pay later, points), purchase orders, price changes, cheques and banking,
an open stock count, two weeks of attendance, targets, queued messages and an insurance claim.
An existing demo folder is not topped up: give -DataDir a new, empty folder to get all of it.

  .\infra\demo\start-demo.ps1 [-DataDir C:\some\folder] [-Days 90]
#>
param(
    [string]$DataDir = (Join-Path $env:USERPROFILE 'madara-demo\data2'),
    [int]$Days = 90
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$service = Join-Path $root 'src\Service\bin\Release\net48\MadaraService.exe'
$client = Join-Path $root 'src\Client\bin\Release\net48\MadaraClient.exe'
foreach ($exe in $service, $client) {
    if (-not (Test-Path $exe)) { throw "Not built yet: $exe (run: dotnet build src\Madara.sln -c Release)" }
}

# Another service on the port would answer the client with its own data.
$busy = New-Object System.Net.Sockets.TcpClient
try { $busy.Connect('localhost', 5100) } catch { }
$inUse = $busy.Connected
$busy.Close()
if ($inUse) { throw 'Port 5100 is already in use. Close the other Madara service window first.' }

# the service and client get the demo folder from this session's environment; put the caller's value back afterwards
$previous = $env:MADARA_DATA
try {
    $env:MADARA_DATA = [System.IO.Path]::GetFullPath($DataDir)
    if (-not (Test-Path (Join-Path $env:MADARA_DATA 'madara.db'))) {
        & $service --seed-demo --days $Days
        if ($LASTEXITCODE -ne 0) { throw 'Sample data was not created.' }
    }

    Start-Process -FilePath $service -ArgumentList '--host', 'http://localhost:5100/'
    Start-Sleep -Seconds 2
    Start-Process -FilePath $client
    Write-Host "Data folder: $env:MADARA_DATA"
    Write-Host 'Log in as owner / 1111 with service URL http://localhost:5100. Close the service window to stop.'
}
finally {
    $env:MADARA_DATA = $previous
}
