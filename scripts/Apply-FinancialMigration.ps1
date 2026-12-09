param(
    [Parameter(Mandatory)][ValidateSet('dev','test')][string]$EnvironmentName,
    [Parameter(Mandatory)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedSqlSha256,
    [ValidateSet('financial-engine','financial-finite-bounds')][string]$ScriptName = 'financial-engine'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$path = Join-Path $root "database/$ScriptName.sql"
if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $ExpectedSqlSha256) { throw 'Reviewed SQL hash mismatch' }
$sql = [IO.File]::ReadAllText($path)
if ($sql -match '(?im)^\s*(DROP|TRUNCATE|DELETE)\s') { throw 'Destructive migration refused' }
$guard = @'
set -euo pipefail
[ "$POSTGRES_DB" = "$1" ] || exit 2
case "$POSTGRES_DB" in yui_dev|yui_test) ;; *) exit 2;; esac
export PGPASSWORD="$(cat /run/secrets/migration)"
check=$(psql -X -h 127.0.0.1 -U "${POSTGRES_DB}_migration" -d "$POSTGRES_DB" -Atc "SELECT current_database()=database_name AND current_user=current_database() || '_migration' AND marker=current_database() || '-foundation-v1' FROM yui_environment.identity")
[ "$check" = t ] || exit 2
history=$(psql -X -h 127.0.0.1 -U "${POSTGRES_DB}_migration" -d "$POSTGRES_DB" -Atc 'SELECT "MigrationId" FROM yui."__EFMigrationsHistory" ORDER BY "MigrationId"')
if [ "$2" = financial-engine ]; then
    [ "$history" = '20261203004109_InitialManagement' ] || exit 2
else
    expected=$(printf '20261203004109_InitialManagement\n20261203111557_FinancialEngine')
    [ "$history" = "$expected" ] || exit 2
fi
psql -X -q -h 127.0.0.1 -U "${POSTGRES_DB}_migration" -d "$POSTGRES_DB" -v ON_ERROR_STOP=1
'@
$output = @($sql | & docker exec -i "yui-$EnvironmentName-postgres" bash -c $guard -- "yui_$EnvironmentName" $ScriptName 2>&1)
if ($LASTEXITCODE -ne 0) { throw 'Financial migration refused or failed; raw diagnostics suppressed.' }
Write-Output "YUI_FINANCIAL_MIGRATION_OK: $EnvironmentName"
