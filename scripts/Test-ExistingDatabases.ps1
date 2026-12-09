param([ValidateSet('before','after')][string]$Phase = 'before')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$folder = Join-Path $root 'docs/evidence/rebranding/delivery'
$null = New-Item -ItemType Directory -Path $folder -Force
$inventory = @(& docker ps -a --format '{{.Names}}|{{.ID}}|{{.Status}}|{{.Ports}}' 2>&1)
if ($LASTEXITCODE -ne 0) { throw 'Docker inventory failed' }
$results = @()
foreach ($environment in @('dev','test')) {
    $container = "yui-$environment-postgres"
    $guard = @'
set -euo pipefail
[ "$POSTGRES_DB" = "$1" ] || exit 2
export PGPASSWORD="$(cat /run/secrets/runtime)"
exec psql -X -q -At -h 127.0.0.1 -U "$POSTGRES_DB"_runtime -d "$POSTGRES_DB" -v ON_ERROR_STOP=1
'@
    $sql = @'
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SELECT json_build_object(
 'database',current_database(),'role',current_user,
 'identityMatches', current_database()=database_name AND current_user=database_name||'_runtime' AND marker=database_name||'-foundation-v1',
 'marker',marker,
 'schemaCreate',has_schema_privilege(current_user,'yui','CREATE'),
 'balanceUpdate',has_column_privilege(current_user,'yui."Accounts"','Balance','UPDATE'),
 'historyDelete',has_table_privilege(current_user,'yui."Transactions"','DELETE'),
 'flagUpdate',has_column_privilege(current_user,'yui."Transactions"','SourceApplied','UPDATE'),
 'legExecute',has_function_privilege(current_user,'yui.apply_financial_leg(uuid,uuid)','EXECUTE'))
FROM yui_environment.identity WHERE database_name=current_database();
WITH account_state AS (
 SELECT a."Balance",COALESCE(m.expected,0) expected FROM yui."Accounts" a
 LEFT JOIN LATERAL (
 SELECT sum(CASE WHEN t."TargetAccountId"=a."Id" THEN t."Amount" ELSE 0 END
 -CASE WHEN t."SourceAccountId"=a."Id" THEN t."Amount" ELSE 0 END) expected
 FROM yui."Transactions" t WHERE t."Status"='Success'
 AND (t."SourceAccountId"=a."Id" OR t."TargetAccountId"=a."Id")) m ON true
)
SELECT json_build_object('accounts',count(*),
 'negativeBalances',count(*) FILTER(WHERE "Balance"<0),
 'mismatches',count(*) FILTER(WHERE "Balance"<>expected),
 'difference',COALESCE(sum("Balance"-expected),0)::text,
 'pending',(SELECT count(*) FROM yui."Transactions" WHERE "Status"='Pending'),
 'benchmarkSeed',(SELECT count(*) FROM yui."Transactions" WHERE "IdempotencyKey" LIKE '7241ea9f7e7c44d69d9f38fffce11abe-seed-%'))
FROM account_state;
COMMIT;
'@
    $output = @($sql | & docker exec -i $container bash -c $guard -- "yui_$environment" 2>&1)
    $code = $LASTEXITCODE
    if ($code -ne 0) { throw "Read-only $environment verification failed; diagnostics suppressed" }
    $rows = @($output | ForEach-Object { $_.ToString() | ConvertFrom-Json })
    if ($rows.Count -ne 2 -or -not $rows[0].identityMatches -or $rows[0].schemaCreate -or $rows[0].balanceUpdate -or $rows[0].historyDelete -or $rows[0].flagUpdate -or -not $rows[0].legExecute) { throw 'Existing environment identity/privilege assertion failed' }
    if ($rows[1].negativeBalances -ne 0 -or $rows[1].mismatches -ne 0 -or [decimal]$rows[1].difference -ne 0 -or $rows[1].pending -ne 0) { throw 'Existing environment financial integrity assertion failed' }
    if ($environment -eq 'test' -and $rows[1].benchmarkSeed -ne 100000) { throw 'Existing benchmark seed must remain intact' }
    $results += [pscustomobject]@{Container=$container;ExitCode=$code;Identity=$rows[0];Integrity=$rows[1]}
}
$report = [pscustomobject]@{Command="scripts/Test-ExistingDatabases.ps1 -Phase $Phase (docker ps and fixed-target read-only psql; SQL retained in script)";Utc=[DateTime]::UtcNow.ToString('o');ExitCode=0;Inventory=$inventory;Databases=$results}
$json = $report | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText((Join-Path $folder "existing-$Phase.json"),$json)
Write-Output $json
