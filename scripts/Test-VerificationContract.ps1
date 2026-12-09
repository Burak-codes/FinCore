$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$contract = [IO.File]::ReadAllText((Join-Path $root 'contracts/verification-contract.yaml'))
$acceptance = [IO.File]::ReadAllText((Join-Path $root 'docs/acceptance-tests.md'))
$invariants = [IO.File]::ReadAllText((Join-Path $root 'docs/invariants.md'))
$requirementRows = @($acceptance -split '\r?\n' | Where-Object { $_ -match '^\| REQ-[A-Z][0-9]{2} \|' })
if ($requirementRows.Count -ne 51) { throw 'Expected51 requirement rows' }
foreach ($row in $requirementRows) {
    $cells = $row.Split('|'); $state = $cells[$cells.Length-2].Trim()
    if ($state -notmatch '^(MET|UNMET|UNVERIFIED)(\s|$)') { throw 'Unsupported RTM status' }
}
$missing = @()
foreach ($match in [regex]::Matches($contract,'\bREQ-[A-Z][0-9]{2}\b')) {
    if ($acceptance -notmatch ('(?m)^\| '+[regex]::Escape($match.Value)+' \|')) { $missing += $match.Value }
}
foreach ($match in [regex]::Matches($contract,'\bINV-[0-9]{2}\b')) {
    if ($invariants -notmatch ('(?m)^\| '+[regex]::Escape($match.Value)+' \|')) { $missing += $match.Value }
}
if ($missing.Count) { throw ('Unknown contract IDs: '+(($missing|Sort-Object -Unique)-join ',')) }
$docker = $requirementRows | Where-Object { $_ -match '^\| REQ-E07 \|' }
if ($docker -match '\| MET') {
    foreach ($path in @('Dockerfile','compose.delivery.yaml','docs/evidence/task010/runtime-summary.json','docs/evidence/task010/http-smoke.json','docs/evidence/task010/delivery-database.json','docs/evidence/task010/image-content-scan.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $root $path))) { throw 'Docker delivery MET requires actual runtime/HTTP/DB/image evidence' }
    }
    foreach ($name in @('runtime-summary','http-smoke','delivery-database','image-content-scan')) {
        $proof = Get-Content -LiteralPath (Join-Path $root "docs/evidence/task010/$name.json") -Raw | ConvertFrom-Json
        if (-not $proof.Passed) { throw 'Docker delivery evidence must be Passed' }
    }
}
foreach ($path in @('docs/status.md','docs/architecture.md','docs/api.md','docs/database.md','docs/invariants.md','docs/acceptance-tests.md')) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $path))) { throw 'Missing verification reference' }
}
Write-Output 'CONTRACT_REFERENCE_STATUS_CHECK_PASS: requirements51; invariant/catalog references present; Docker status bounded by actual delivery evidence when MET'
Write-Output 'LIMITATION: bounded semantic reference/status check, NOT YAML syntax parsing or full CI enforcement'
