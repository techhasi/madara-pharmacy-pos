<#
Builds the owner's demo package: a zip that runs on one Windows PC with sample data. Run on a developer PC.
Holds program files, the .bat launchers, START HERE.txt and the owner guides. Never data, keys, backups or logs:
only the file types listed in $allowed can go in, and the zip is checked again after it is written.
The guides' pictures (docs\owner-guide\shots) go inside the HTML files, so the package has no loose images.

  powershell -ExecutionPolicy RemoteSigned .\infra\package\make-demo-package.ps1 [-OutDir C:\some\folder]
#>
param(
    [string]$OutDir = (Join-Path $env:USERPROFILE 'Downloads')
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Definition   # the script folder, worked out so it also runs on PowerShell 2 (Windows 7)
$root = Split-Path (Split-Path $here -Parent) -Parent
$files = Join-Path $here 'files'
$zip = Join-Path $OutDir ('Madara-POS-demo-{0}.zip' -f (Get-Date -Format 'yyyy-MM-dd'))

& dotnet build (Join-Path $root 'src\Madara.sln') -c Release -nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'The build failed. No package was made.' }

$stage = Join-Path ([IO.Path]::GetTempPath()) ('madara-demo-package-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null

function Copy-Program([string]$from, [string]$to) {
    $from = (Resolve-Path $from).Path
    Get-ChildItem $from -Recurse | Where-Object { -not $_.PSIsContainer -and '.exe', '.dll', '.config' -contains $_.Extension } | ForEach-Object {
        $target = Join-Path $to $_.FullName.Substring($from.Length + 1)
        New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent) | Out-Null
        Copy-Item -LiteralPath $_.FullName -Destination $target
    }
}

# cmd needs CRLF line ends and Notepad needs the BOM to show Sinhala, whatever git checked out
function Copy-Text([string]$name, [string]$to, [bool]$bom) {
    $text = [IO.File]::ReadAllText((Join-Path $files $name)) -replace "`r?`n", "`r`n"
    [IO.File]::WriteAllText((Join-Path $to $name), $text, (New-Object Text.UTF8Encoding($bom)))
}

# each picture goes inside the page, so the guide is one file that opens offline
function Copy-Guide([string]$path, [string]$to) {
    $folder = Split-Path $path -Parent
    $html = [regex]::Replace([IO.File]::ReadAllText($path), 'src="(shots/[^"]+\.png)"', {
        param($found)
        $picture = Join-Path $folder $found.Groups[1].Value
        if (-not (Test-Path -LiteralPath $picture)) { throw "Missing picture in $(Split-Path $path -Leaf): $($found.Groups[1].Value) (run infra\package\retake-guide-shots.ps1)" }
        'src="data:image/png;base64,' + [Convert]::ToBase64String([IO.File]::ReadAllBytes($picture)) + '"'
    })
    if ($html -match '<img[^>]+src="(?!data:)') { throw "A picture is not inside $(Split-Path $path -Leaf)" }
    $target = Join-Path $to (Split-Path $path -Leaf)
    [IO.File]::WriteAllText($target, $html, (New-Object Text.UTF8Encoding($false)))
    $size = (Get-Item -LiteralPath $target).Length / 1MB
    Write-Host ('{0}: {1:N1} MB' -f (Split-Path $path -Leaf), $size)
    if ($size -gt 6) { Write-Warning "$(Split-Path $path -Leaf) is over 6 MB." }
}

try {
    Copy-Program (Join-Path $root 'src\Service\bin\Release\net48') (Join-Path $stage 'app\service')
    Copy-Program (Join-Path $root 'src\Client\bin\Release\net48') (Join-Path $stage 'app\client')
    foreach ($bat in 'Start Madara POS demo.bat', 'Stop Madara POS demo.bat', 'Reset sample data.bat') { Copy-Text $bat $stage $false }
    Copy-Text 'run-service.bat' (Join-Path $stage 'app\service') $false
    Copy-Text 'START HERE.txt' $stage $true

    foreach ($guide in 'README-English.html', 'README-Sinhala.html') {
        $path = Join-Path $root "docs\owner-guide\$guide"
        if (Test-Path $path) { Copy-Guide $path $stage }
        else { Write-Warning "$guide is not written yet: the package does not have it." }
    }

    foreach ($needed in 'app\service\MadaraService.exe', 'app\client\MadaraClient.exe',
                        'app\service\x86\SQLite.Interop.dll', 'app\service\x64\SQLite.Interop.dll') {
        if (-not (Test-Path (Join-Path $stage $needed))) { throw "Missing from the package: $needed" }
    }

    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    if (Test-Path $zip) { Remove-Item -LiteralPath $zip }
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        Get-ChildItem $stage -Recurse | Where-Object { -not $_.PSIsContainer } | ForEach-Object {
            $entry = $_.FullName.Substring($stage.Length + 1).Replace('\', '/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $_.FullName, $entry, 'Optimal') | Out-Null
        }
    }
    finally { $archive.Dispose() }
}
finally { Remove-Item -LiteralPath $stage -Recurse -Force }

$allowed = '.exe', '.dll', '.config', '.bat', '.txt', '.html'
$forbidden = '(^|/)(Information|\.claude|proto|demo-data[^/]*|Tests)(/|$)|Madara\.Tests|xunit'
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try { $entries = @($archive.Entries | ForEach-Object { $_.FullName }) }
finally { $archive.Dispose() }
$entries | Sort-Object
$bad = @($entries | Where-Object { $allowed -notcontains [IO.Path]::GetExtension($_).ToLowerInvariant() -or $_ -match $forbidden })
if ($bad.Count -gt 0) {
    Remove-Item -LiteralPath $zip
    throw "Forbidden files in the package, zip removed: $($bad -join ', ')"
}
'{0} files, {1:N1} MB: {2}' -f $entries.Count, ((Get-Item $zip).Length / 1MB), $zip
