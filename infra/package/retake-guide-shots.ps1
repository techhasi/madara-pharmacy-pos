<#
Retakes the pictures in docs\owner-guide\shots from fresh sample data, then builds the demo package with them.
Run on a developer PC. The sample data goes in a new temporary folder that is removed afterwards.

  powershell -ExecutionPolicy RemoteSigned .\infra\package\retake-guide-shots.ps1 [-OutDir C:\some\folder] [-NoPackage]
#>
param(
    [string]$OutDir = (Join-Path $env:USERPROFILE 'Downloads'),
    [switch]$NoPackage
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Definition   # the script folder, worked out so it also runs on PowerShell 2 (Windows 7)
$root = Split-Path (Split-Path $here -Parent) -Parent
$shots = Join-Path $root 'docs\owner-guide\shots'

& dotnet build (Join-Path $root 'src\Madara.sln') -c Release -nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'The build failed. No pictures were taken.' }

$data = Join-Path ([IO.Path]::GetTempPath()) ('madara-guide-shots-' + [Guid]::NewGuid().ToString('N'))
$previous = $env:MADARA_DATA, $env:MADARA_GUIDE_DATA, $env:MADARA_GUIDE_SHOTS
try {
    $env:MADARA_DATA = $env:MADARA_GUIDE_DATA = $data
    $env:MADARA_GUIDE_SHOTS = $shots
    & (Join-Path $root 'src\Service\bin\Release\net48\MadaraService.exe') --seed-demo --days 90
    if ($LASTEXITCODE -ne 0) { throw 'Sample data was not created.' }

    # old pictures go first, so a screen that is gone leaves none behind
    if (Test-Path $shots) { Get-ChildItem $shots -Filter '??-*.png' | Remove-Item }
    & dotnet test (Join-Path $root 'src\Tests\Madara.Tests.csproj') -c Release --no-build --nologo --filter 'FullyQualifiedName~Madara.Tests.GuideShots'
    if ($LASTEXITCODE -ne 0) { throw 'Not every picture was taken: see the messages above.' }
}
finally {
    $env:MADARA_DATA, $env:MADARA_GUIDE_DATA, $env:MADARA_GUIDE_SHOTS = $previous
    if (Test-Path $data) { Remove-Item -LiteralPath $data -Recurse -Force }
}

Get-ChildItem $shots -Filter *.png | ForEach-Object { '{0,6:N0} KB  {1}' -f ($_.Length / 1KB), $_.Name }
if (-not $NoPackage) { & (Join-Path $here 'make-demo-package.ps1') -OutDir $OutDir }
