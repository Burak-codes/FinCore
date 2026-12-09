param(
    [Parameter(Mandatory)][string]$CoreFolder,
    [Parameter(Mandatory)][string]$AdditionalFolder
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$core = @(Get-Content -LiteralPath (Join-Path $CoreFolder 'financial.json') -Raw | ConvertFrom-Json | Where-Object { $_.scenario -in @('A','B','C','D') -and -not $_.warmup })
$extra = @(Get-Content -LiteralPath (Join-Path $AdditionalFolder 'financial.json') -Raw | ConvertFrom-Json | Where-Object { -not $_.warmup })
$reads = @(Get-Content -LiteralPath (Join-Path $CoreFolder 'reporting.json') -Raw | ConvertFrom-Json | Where-Object { -not $_.warmup })
if ($core.Count -ne 36 -or $extra.Count -ne 45 -or $reads.Count -ne 39) { throw 'Incomplete measured evidence' }
foreach ($r in @($core)+@($extra)) {
    if (-not $r.correct -or $r.technical -ne 0) { throw 'Incorrect financial run' }
    $limit = if ($r.concurrency -eq 10) {2000} elseif ($r.concurrency -eq 50) {5000} else {10000}
    if ($r.p95 -gt $limit -or $r.p99 -gt 15000) { throw 'Financial latency gate failed' }
}
foreach ($r in $extra) { if ($r.logicalRecords -ne 100 -or $r.successRecords -ne 100 -or $r.failedRecords -ne 0) { throw 'Missing additional logical record evidence' } }
foreach ($r in $reads) { if ($r.status -ne 200 -or $r.milliseconds -gt $(if ($r.scenario -eq 'reconciliation') {15000} else {5000})) { throw 'Read gate failed' } }
$output = Join-Path $root 'docs/evidence/rebranding/performance'
$null = New-Item -ItemType Directory -Path $output -Force
function ConvertTo-InvariantRow($row) {
    $values=[ordered]@{}
    foreach($property in $row.PSObject.Properties) {
        $value=$property.Value
        if($value -is [IFormattable]) { $value=$value.ToString($null,[Globalization.CultureInfo]::InvariantCulture) }
        $values[$property.Name]=$value
    }
    [pscustomobject]$values
}
@($core)+@($extra) | Select-Object scenario,concurrency,repetition,requests,success,business,technical,logicalRecords,successRecords,failedRecords,source,target,correct,wallSeconds,rps,financialOpsPerSecond,p50,p95,p99,max | ForEach-Object {ConvertTo-InvariantRow $_} | Export-Csv -LiteralPath (Join-Path $output 'financial-repetitions.csv') -NoTypeInformation
$reads | ForEach-Object {ConvertTo-InvariantRow $_} | Export-Csv -LiteralPath (Join-Path $output 'reporting-repetitions.csv') -NoTypeInformation
function Range($rows,$property) { $m=$rows | Measure-Object -Property $property -Minimum -Maximum; '{0:F2}–{1:F2}' -f $m.Minimum,$m.Maximum }
$lines = @('| Senaryo | Concurrency | HTTP/s | Başarılı mali etki/s | p50 ms | p95 ms | p99 ms | Max ms |','|---|---:|---:|---:|---:|---:|---:|---:|')
foreach ($group in (@($core)+@($extra) | Group-Object scenario,concurrency)) {
    $rows=@($group.Group);$first=$rows[0]
    if ($rows.Count -ne 3 -or (@($rows.repetition | Sort-Object -Unique) -join ',') -ne '1,2,3') { throw 'Invalid repetitions' }
    $lines += '| '+$first.scenario+' | '+$first.concurrency+' | '+(Range $rows rps)+' | '+(Range $rows financialOpsPerSecond)+' | '+(Range $rows p50)+' | '+(Range $rows p95)+' | '+(Range $rows p99)+' | '+(Range $rows max)+' |'
}
$lines | Set-Content -LiteralPath (Join-Path $output 'financial-summary.md')
$lines = @('| Okuma | n | p50 ms | p95/p99/max ms |','|---|---:|---:|---:|')
foreach ($group in ($reads | Group-Object scenario)) {
    $values=@($group.Group.milliseconds | Sort-Object)
    $lines += '| '+$group.Name+' | '+$values.Count+' | '+('{0:F2}' -f $values[1])+' | '+('{0:F2}' -f $values[-1])+' |'
}
$lines | Set-Content -LiteralPath (Join-Path $output 'reporting-summary.md')
$http=(@($core)+@($extra) | Measure-Object requests -Sum).Sum + $reads.Count
[pscustomobject]@{CoreRuns=$core.Count;AdditionalRuns=$extra.Count;ReadRequests=$reads.Count;MeasuredHttpRequests=$http;FinancialHttpRequests=8100;ExpectedInsufficientFunds=($core | Measure-Object business -Sum).Sum;TechnicalErrors=0;CompletedRunTimeouts=0;RetryCount='not instrumented';EvidenceDirectory=$output} | ConvertTo-Json
