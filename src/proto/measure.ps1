# Madara Pharmacy POS – Prototype Measurement Script
# Run on the target Windows 8.1 PC (or any Windows PC) with the service running.
# Usage:
#   1. Start MadaraService.exe first (opens a console window)
#   2. In another window: .\measure.ps1
#   3. The script measures search, add-item and save-bill latency over HTTP
#
# Targets (weakest counter PC):
#   Search  < 100 ms (service-side)
#   Save    < 500 ms (service-side)
# Network round-trip adds ~1–5 ms on the same LAN.

$base = "http://localhost:5100"

function Invoke-Timed([string]$label, [scriptblock]$block) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $result = & $block
    $sw.Stop()
    [PSCustomObject]@{ Label = $label; Ms = $sw.ElapsedMilliseconds; Result = $result }
}

Write-Host "`n=== Madara POS Prototype – Performance Measurement ===" -ForegroundColor Cyan
Write-Host "Service: $base"
Write-Host ""

# ── 1. Ping ───────────────────────────────────────────────────────────────────
$ping = Invoke-Timed "Ping (health check)" {
    (Invoke-RestMethod "$base/api/ping").ok
}
Write-Host ("Ping:         {0,6} ms  ok={1}" -f $ping.Ms, $ping.Result)

# ── 2. Cold search (first query) ──────────────────────────────────────────────
$cold = Invoke-Timed "Search COLD 'para'" {
    Invoke-RestMethod "$base/api/items?q=para"
}
$svcMs = $cold.Result.ms
Write-Host ("Search cold:  {0,6} ms  (svc={1} ms, {2} results)" -f $cold.Ms, $svcMs, $cold.Result.results.Count)

# ── 3. Warm searches ──────────────────────────────────────────────────────────
$terms = @("amox","metf","ibup","omep","ator","clot","furos","simv","cetir","doxyc")
$results = @()
foreach ($t in $terms) {
    $r = Invoke-Timed "Search warm '$t'" {
        (Invoke-RestMethod "$base/api/items?q=$t").ms
    }
    $results += $r
}
$avgSvc = ($results | ForEach-Object { $_.Result } | Measure-Object -Average).Average
$maxSvc = ($results | ForEach-Object { $_.Result } | Measure-Object -Maximum).Maximum
$avgRtt = ($results | ForEach-Object { $_.Ms  } | Measure-Object -Average).Average
Write-Host ("Search warm:  avg svc={0:N0} ms  max svc={1} ms  avg rtt={2:N0} ms" -f $avgSvc, $maxSvc, $avgRtt)

# ── 4. Barcode lookup ─────────────────────────────────────────────────────────
$bc = Invoke-Timed "Barcode lookup '8800000001001'" {
    Invoke-RestMethod "$base/api/items?q=8800000001001"
}
Write-Host ("Barcode:      {0,6} ms  (svc={1} ms, {2} results)" -f $bc.Ms, $bc.Result.ms, $bc.Result.results.Count)

# ── 5. Save bill (5 lines) ────────────────────────────────────────────────────
# Get 5 real item IDs first
$items5 = (Invoke-RestMethod "$base/api/items?q=tab").results | Select-Object -First 5
$billPayload = @{
    lines = @(
        $items5 | ForEach-Object { @{ item_id = $_.id; qty = 2; unit_cents = $_.unit_cents } }
    )
} | ConvertTo-Json -Depth 5

$saves = @()
1..5 | ForEach-Object {
    $r = Invoke-Timed "Save bill (5 lines)" {
        $resp = Invoke-RestMethod -Method Post -Uri "$base/api/bills" `
            -Body $billPayload -ContentType "application/json"
        $resp.ms
    }
    $saves += $r
}
$avgSave = ($saves | ForEach-Object { $_.Result } | Measure-Object -Average).Average
$maxSave = ($saves | ForEach-Object { $_.Result } | Measure-Object -Maximum).Maximum
Write-Host ("Save bill:    avg svc={0:N0} ms  max svc={1} ms" -f $avgSave, $maxSave)

# ── Summary ───────────────────────────────────────────────────────────────────
Write-Host ""
Write-Host "=== PASS / FAIL vs targets ===" -ForegroundColor Cyan
$ok = $true

function Check([string]$name, [double]$val, [double]$limit) {
    $pass = $val -le $limit
    $col  = if ($pass) { "Green" } else { "Red" }
    $sym  = if ($pass) { "PASS" } else { "FAIL" }
    Write-Host ("  {0,-20} {1,6:N0} ms  (target <{2} ms)  [{3}]" -f $name, $val, $limit, $sym) -ForegroundColor $col
    return $pass
}

$ok = (Check "Search warm avg"  $avgSvc  100) -and $ok
$ok = (Check "Search warm max"  $maxSvc  200) -and $ok
$ok = (Check "Save bill avg"    $avgSave 500) -and $ok
$ok = (Check "Save bill max"    $maxSave 500) -and $ok

Write-Host ""
if ($ok) {
    Write-Host "All targets MET on this machine." -ForegroundColor Green
} else {
    Write-Host "Some targets MISSED. Run on the actual Windows 8.1 counter PC for the definitive result." -ForegroundColor Yellow
}
Write-Host ""
Write-Host "NOTE: These are service-side times only."
Write-Host "      Network round-trip on a LAN switch adds ~1-5 ms."
Write-Host "      App startup time must be measured manually: time from double-click to usable window."
Write-Host ""

# ── System info ───────────────────────────────────────────────────────────────
Write-Host "=== Machine info ===" -ForegroundColor Cyan
$os  = Get-CimInstance Win32_OperatingSystem
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$ram = [math]::Round($os.TotalVisibleMemorySize / 1MB, 1)
Write-Host "  OS:  $($os.Caption) $($os.OSArchitecture)"
Write-Host "  CPU: $($cpu.Name)"
Write-Host "  RAM: $ram GB"
Write-Host ""
