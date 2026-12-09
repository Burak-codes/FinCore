param([ValidateSet('initial-management','financial-engine','financial-finite-bounds','reporting-date-index')][string]$StartAt = 'initial-management')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$folder = Join-Path $root 'docs/evidence/rebranding/delivery'
$null = New-Item -ItemType Directory -Path $folder -Force
$steps = @(
    @('initial-management','20261203004109_InitialManagement','E2F4D777BA5C4437A5DC7AF863D86F6A8F8E09EFDFD9AA312D4FE13DB0307122'),
    @('financial-engine','20261203111557_FinancialEngine','1CDE92AAD09DAEC3D68ADEEB7134DA154F43EC7D455F1FAAD195DFC14C63386F'),
    @('financial-finite-bounds','20261203112916_FinancialFiniteBounds','3D3A24DAAEBC235F6D78F48FFA6E307D9D73233182F6BEF785DA5E47442328D2'),
    @('reporting-date-index','20261203120514_ReportingDateIndex','29BE5EDB98DDA7819B853703B8FB74ABF9AAEBDC987D5BF389DF2558DB67EEF7')
)
$guard = @'
set -euo pipefail
[ "$POSTGRES_DB" = yui_delivery ] || exit 2
export PGPASSWORD="$(cat /run/secrets/migration)"
check=$(psql -X -At -h 127.0.0.1 -U yui_delivery_migration -d yui_delivery -c "SELECT current_database()='yui_delivery' AND current_user='yui_delivery_migration' AND marker='yui_delivery-foundation-v1' FROM yui_environment.identity WHERE database_name=current_database()")
[ "$check" = t ] || exit 2
if [ "$1" = empty ]; then
  empty=$(psql -X -At -h 127.0.0.1 -U yui_delivery_migration -d yui_delivery -c "SELECT count(*)=0 FROM information_schema.tables WHERE table_schema='yui'")
  [ "$empty" = t ] || exit 2
else
  history=$(psql -X -At -h 127.0.0.1 -U yui_delivery_migration -d yui_delivery -c 'SELECT "MigrationId" FROM yui."__EFMigrationsHistory" ORDER BY "MigrationId"')
  [ "$history" = "$1" ] || exit 2
fi
exec psql -X -q -h 127.0.0.1 -U yui_delivery_migration -d yui_delivery -v ON_ERROR_STOP=1
'@
$prior = @()
$records = @()
$newline = [string][char]10
$started = $false
foreach ($step in $steps) {
    if ($step[0] -eq $StartAt) { $started = $true }
    if (-not $started) { $prior += $step[1]; continue } # Explicit reviewed recovery only; first pending step revalidates exact previous history.
    $path = Join-Path $root ("database/" + $step[0] + ".sql")
    if ((Get-FileHash -LiteralPath $path).Hash -ne $step[2]) { throw 'Reviewed migration hash mismatch' }
    $sql = [IO.File]::ReadAllText($path)
    if ($sql -match '(?im)^\s*(DELETE|TRUNCATE|DROP)\s') { throw 'Destructive SQL refused' }
    if ($prior.Count -eq 0) {
        $grantsPath = Join-Path $root 'database/management-runtime-grants.sql'
        if ((Get-FileHash -LiteralPath $grantsPath).Hash -ne '92E21C0ED8E3019341241F603D5B20F9DDDAE4F7E77D101A54C91B625BFF5C5C') { throw 'Reviewed grant hash mismatch' }
        $sql += $newline + 'BEGIN;' + $newline + [IO.File]::ReadAllText($grantsPath) + $newline + 'COMMIT;'
    }
    $expected = if ($prior.Count -eq 0) { 'empty' } else { $prior -join $newline }
    $output = @($sql | & docker exec -i yui-delivery-postgres bash -c $guard -- $expected 2>&1)
    $code = $LASTEXITCODE
    $records += [pscustomobject]@{Script=$step[0];Migration=$step[1];Sha256=$step[2];ExpectedPrevious=$expected;Database='yui_delivery';Role='yui_delivery_migration';ExitCode=$code;Output=@($output | ForEach-Object ToString)}
    $records | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $folder 'delivery-migrations.json') -Encoding UTF8
    if ($code -ne 0) { throw 'Delivery migration failed/refused. Stop; do not reset or delete the database.' }
    $prior += $step[1]
}
Write-Output 'DELIVERY_MIGRATIONS_PASS: four ordered migrations + minimum grants; dedicated migration identity; no cleanup'
