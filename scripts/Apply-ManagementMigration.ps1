param([Parameter(Mandatory)][ValidateSet('dev','test')][string]$EnvironmentName)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$sqlPath = Join-Path $root 'database/initial-management.sql'
$sql = [IO.File]::ReadAllText($sqlPath)
if ($sql -match '(?im)^\s*(DROP|TRUNCATE|DELETE)\s') { throw 'Destructive migration refused' }
$container = "yui-$EnvironmentName-postgres"
$guard = @'
set -euo pipefail
case "$POSTGRES_DB" in yui_dev|yui_test) ;; *) exit 2;; esac
[ "$POSTGRES_DB" = "$1" ] || exit 2
export PGPASSWORD="$(cat /run/secrets/migration)"
check=$(psql -X -h 127.0.0.1 -U "${POSTGRES_DB}_migration" -d "$POSTGRES_DB" -Atc "SELECT current_database()=database_name AND current_user=current_database() || '_migration' AND marker=current_database() || '-foundation-v1' FROM yui_environment.identity")
[ "$check" = t ] || exit 2
psql -X -q -h 127.0.0.1 -U "${POSTGRES_DB}_migration" -d "$POSTGRES_DB" -v ON_ERROR_STOP=1
'@
# Up script includes its own explicit transaction. No credential arguments/output.
$output = @($sql | & docker exec -i $container bash -c $guard -- "yui_$EnvironmentName" 2>&1)
if ($LASTEXITCODE -ne 0) { throw 'Migration failed; raw diagnostics suppressed. Inspect non-secret target/script before retry.' }
$grants = [IO.File]::ReadAllText((Join-Path $root 'database/management-runtime-grants.sql'))
$output = @(("BEGIN;`n" + $grants + "`nCOMMIT;") | & docker exec -i $container bash -c $guard -- "yui_$EnvironmentName" 2>&1)
if ($LASTEXITCODE -ne 0) { throw 'Runtime grants failed; raw diagnostics suppressed.' }
Write-Output "YUI_MANAGEMENT_MIGRATION_AND_GRANTS_OK: $EnvironmentName"
