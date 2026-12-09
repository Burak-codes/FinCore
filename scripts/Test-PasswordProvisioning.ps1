param([ValidateSet('yui-security-canary','yui-security-canary-b')][string]$ContainerName = 'yui-security-canary-b', [switch]$VerifyExisting)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SecretAcl.ps1')
$root = Split-Path $PSScriptRoot -Parent
$directory = Join-Path $root ".local/$ContainerName"
$null = New-Item -ItemType Directory -Path $directory -Force
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
Protect-YuiSecretPath -Path $directory -UserSid $sid -Directory
$values = @{}
foreach ($name in @('admin','migration','runtime')) {
    if ($VerifyExisting) { $values[$name] = [IO.File]::ReadAllText((Join-Path $directory $name)).Trim() }
    else {
        $values[$name] = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
        [IO.File]::WriteAllText((Join-Path $directory $name), $values[$name])
    }
}
$image = 'postgres:18.7-bookworm@sha256:e7213419f07ddec4185ba84d357ab644cf19c52e7ef95ac59ff37cb6c8e1c763'
# No ports, network, persistent volume, production credentials or image pull.
if (-not $VerifyExisting) {
$null = & docker run -d --name $ContainerName --network none --pull never --tmpfs /var/lib/postgresql `
    --mount "type=bind,source=$directory,target=/run/secrets,readonly" `
    --mount "type=bind,source=$root/database/bootstrap.sh,target=/docker-entrypoint-initdb.d/10-yui.sh,readonly" `
    --mount "type=bind,source=$root/database/assign-password.bash,target=/opt/yui/assign-password.bash,readonly" `
    -e POSTGRES_USER=yui_bootstrap -e POSTGRES_DB=yui_test -e POSTGRES_PASSWORD_FILE=/run/secrets/admin $image
if ($LASTEXITCODE -ne 0) { throw 'Canary container creation failed' }
}
$ready = $false
for ($i=0; $i -lt 30; $i++) {
    $null = & docker exec $ContainerName psql -X -U yui_bootstrap -d yui_test -Atc "SELECT marker FROM yui_environment.identity" 2>$null
    if ($LASTEXITCODE -eq 0) { $ready=$true; break }
    Start-Sleep -Seconds 1
}
if (-not $ready) { throw 'Canary bootstrap did not complete; raw logs suppressed' }
# Deliberately enable statement logging in the disposable cluster after init.
$null = & docker exec $ContainerName psql -X -U yui_bootstrap -d yui_test -c "ALTER SYSTEM SET log_statement = 'all'" -c 'SELECT pg_reload_conf()'
if ($LASTEXITCODE -ne 0) { throw 'Canary logging setup failed' }
$logging = @(& docker exec $ContainerName psql -X -U yui_bootstrap -d yui_test -Atc 'SHOW log_statement' 2>&1)
if ($LASTEXITCODE -ne 0 -or ($logging -join '').Trim() -ne 'all') { throw 'Canary statement logging positive control failed' }
$clients = @()
foreach ($role in @('yui_test_runtime','yui_missing_canary')) {
    $value = $values.runtime
    $output = @($value | & docker exec -i $ContainerName bash /opt/yui/assign-password.bash $role 2>&1)
    $code = $LASTEXITCODE
    $clients += ($output -join "`n")
    if (($role -eq 'yui_test_runtime' -and $code -ne 0) -or ($role -eq 'yui_missing_canary' -and $code -eq 0)) {
        throw 'Unexpected canary password assignment outcome; raw output suppressed'
    }
    Write-Output "CANARY_ASSIGNMENT: $role exit=$code"
}
# Prove native assignment gives a usable SCRAM-authenticated TCP login.
$loginScript = 'export PGPASSWORD="$(cat /run/secrets/runtime)"; psql -X -h 127.0.0.1 -U yui_test_runtime -d yui_test -Atc "SELECT 1"'
$login = @(& docker exec $ContainerName bash -c $loginScript 2>&1)
if ($LASTEXITCODE -ne 0 -or ($login -join '').Trim() -ne '1') { throw 'Canary fresh login failed; raw diagnostics suppressed' }
$logs = @(& docker logs $ContainerName 2>&1) -join "`n"
if ($LASTEXITCODE -ne 0) { throw 'Canary log collection failed' }
if (-not $logs.Contains('yui_missing_canary')) { throw 'Forced server error was not observed in Docker/server logs' }
$combined = ($clients -join "`n") + "`n" + $logs
foreach ($value in $values.Values) { if ($combined.Contains($value)) { throw 'CANARY_EXPOSURE_DETECTED (value suppressed)' } }
if ($combined -match 'SCRAM-SHA-256\$[0-9]+:') { throw 'VERIFIER_EXPOSURE_DETECTED (value suppressed)' }
Write-Output 'CANARY_NORMAL_ERROR_CLIENT_SERVER_DOCKER_LOG_SCAN_PASS; NO_PASSWORD_OR_VERIFIER_EXPOSURE'
Write-Output 'CANARY_FRESH_RUNTIME_TCP_LOGIN_PASS'
Write-Output 'STATEMENT_LOGGING_ALL_AND_FORCED_SERVER_ERROR_CONTROLS_PASS'
