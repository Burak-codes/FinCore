. (Join-Path $PSScriptRoot 'Delivery.Common.ps1')
$guard = @'
set -euo pipefail
[ "$POSTGRES_DB" = yui_delivery ] || exit 2
export PGPASSWORD="$(cat /run/secrets/runtime)"
exec psql -X -q -At -h 127.0.0.1 -U yui_delivery_runtime -d yui_delivery -v ON_ERROR_STOP=1
'@
$sql = [IO.File]::ReadAllText((Join-Path $deliveryRoot 'database/delivery-verify.sql'))
$output = @($sql | & docker exec -i yui-delivery-postgres bash -c $guard 2>&1)
$code = $LASTEXITCODE
if ($code -ne 0) { throw 'Delivery read-only database verification failed; diagnostics suppressed' }
$rows = @($output | ForEach-Object { $_.ToString() | ConvertFrom-Json })
$report = [pscustomobject]@{Command='docker exec -i yui-delivery-postgres; fixed runtime psql READ ONLY RR; database/delivery-verify.sql';Utc=[DateTime]::UtcNow.ToString('o');ExitCode=$code;Results=$rows;Passed=$false}
if ($rows.Count -ne 4) { throw 'Expected four database result rows' }
$p=$rows[0]; $f=$rows[1]; $t=$rows[2]; $hashes=$rows[3]
$pass = $p.identityMatches -and -not $p.schemaCreate -and -not $p.balanceUpdate -and -not $p.ownerUpdate -and -not $p.historyDelete -and -not $p.flagUpdate -and $p.legExecute -and -not $p.privilegedRole -and -not $p.migrationMember -and $p.legOwner -eq 'yui_delivery_migration' -and $p.legSecurityDefiner -and ($p.legSearchPath -contains 'search_path=pg_catalog, yui')
$pass = $pass -and -not $p.publicLegExecute
$pass = $pass -and $f.accounts -eq 2 -and [decimal]$f.actualBalance -eq 900 -and $f.negativeBalances -eq 0 -and $f.mismatches -eq 0 -and [decimal]$f.difference -eq 0 -and $f.pending -eq 0 -and $f.records -eq 4 -and $f.success -eq 3 -and $f.failed -eq 1
$pass = $pass -and [decimal]$t.inflow -eq 1000 -and [decimal]$t.outflow -eq 100 -and [decimal]$t.internalTransferVolume -eq 300 -and $hashes.customers -eq 2 -and $hashes.distinctHashes -eq 2 -and $hashes.identityHashes
$report.Passed = [bool]$pass
[IO.File]::WriteAllText((Join-Path $deliveryEvidence 'delivery-database.json'),($report | ConvertTo-Json -Depth 9))
if (-not $pass) { throw 'Delivery database assertion failed; inspect sanitized evidence; no automatic correction' }
Write-Output 'DELIVERY_DATABASE_PASS: runtime privileges; migration-owned function; whole-scope money/status/reconciliation; two distinct Identity hashes'
