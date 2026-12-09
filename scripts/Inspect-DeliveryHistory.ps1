param([ValidateSet(1,4)][int]$ExpectedCount)
. (Join-Path $PSScriptRoot 'Delivery.Common.ps1')
$query = @'
set -euo pipefail
[ "$POSTGRES_DB" = yui_delivery ] || exit 2
export PGPASSWORD="$(cat /run/secrets/migration)"
psql -X -q -At -h 127.0.0.1 -U yui_delivery_migration -d yui_delivery -v ON_ERROR_STOP=1 <<'SQL'
BEGIN READ ONLY;
SELECT json_build_object('database',current_database(),'role',current_user,'marker',marker,
 'identityMatches',current_database()='yui_delivery' AND current_user='yui_delivery_migration' AND marker='yui_delivery-foundation-v1',
 'history',(SELECT array_agg("MigrationId" ORDER BY "MigrationId") FROM yui."__EFMigrationsHistory"),
 'transactionsExist',to_regclass('yui."Transactions"') IS NOT NULL)
FROM yui_environment.identity WHERE database_name=current_database();
COMMIT;
SQL
'@
$result = Invoke-YuiDeliveryDocker -Stage ("migration-history-"+$ExpectedCount) -Arguments @('exec','yui-delivery-postgres','bash','-c',$query)
$state = $result.Output | ConvertFrom-Json
$expected = @('20261203004109_InitialManagement','20261203111557_FinancialEngine','20261203112916_FinancialFiniteBounds','20261203120514_ReportingDateIndex') | Select-Object -First $ExpectedCount
if (-not $state.identityMatches -or @($state.history).Count -ne $ExpectedCount -or ($state.history -join '|') -ne ($expected -join '|') -or $state.transactionsExist -ne ($ExpectedCount -eq 4)) { throw 'Unexpected delivery migration state; no automatic recovery' }
Write-Output ("DELIVERY_HISTORY_PASS: "+$ExpectedCount+" exact migrations; fixed target and marker; transaction schema presence as expected")
