param([switch]$Resume)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SecretAcl.ps1')
$root = Split-Path $PSScriptRoot -Parent
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$stage = Join-Path $root '.local/rotation'
$null = New-Item -ItemType Directory -Path $stage -Force
Protect-YuiSecretPath -Path $stage -UserSid $sid -Directory
$journal = Join-Path $stage 'progress.txt'
if ((Test-Path -LiteralPath $journal) -and -not $Resume) { throw 'Existing rotation journal: inspect recovery state before repeating' }
$helper = [IO.File]::ReadAllText((Join-Path $root 'database/assign-password.bash')).Replace("`r", '')
$verify = @'
IFS= read -r PGPASSWORD
PGPASSWORD="${PGPASSWORD%$'\r'}"
export PGPASSWORD
psql -X -h 127.0.0.1 -U "$1" -d "$POSTGRES_DB" -Atc 'SELECT 1'
'@
foreach ($environment in @('dev','test')) {
    $container = "yui-$environment-postgres"
    foreach ($kind in @('runtime','migration','admin')) {
        $role = if ($kind -eq 'admin') { 'yui_bootstrap' } else { "yui_${environment}_${kind}" }
        $path = Join-Path $root ".local/secrets/$environment-$kind"
        $pending = Join-Path $stage "$environment-$kind"
        $history = if(Test-Path $journal){ @(Get-Content $journal) } else { @() }
        if ($history -contains "$environment/$kind FRESH_LOGIN_PASS_OLD_REJECTED") { continue }
        if ($history -contains "$environment/$kind DB_CHANGED") {
            if (-not $Resume) { throw 'Recovery requires explicit resume' }
            $recovered = [IO.File]::ReadAllText($pending).Trim()
            $output = @($recovered | & docker exec -i $container bash -c $verify -- $role 2>&1)
            if($LASTEXITCODE -ne 0 -or ($output -join '').Trim() -ne '1'){throw 'Staged credential recovery verification failed'}
            [IO.File]::WriteAllText($path, $recovered)
            Protect-YuiSecretPath -Path $path -UserSid $sid
            Add-Content -LiteralPath $journal -Value "$environment/$kind RECOVERED_CONSISTENT; rerotate with known prior value"
            $recovered=$null
        }
        $old = [IO.File]::ReadAllText($path).Trim()
        $fresh = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
        [IO.File]::WriteAllText($pending, $fresh)
        Protect-YuiSecretPath -Path $pending -UserSid $sid
        $output = @($fresh | & docker exec -i $container bash -c $helper -- $role 2>&1)
        if ($LASTEXITCODE -ne 0) { throw "Password assignment failed for $environment/$kind; raw diagnostics suppressed" }
        Add-Content -LiteralPath $journal -Value "$environment/$kind DB_CHANGED"
        $output = @($fresh | & docker exec -i $container bash -c $verify -- $role 2>&1)
        if ($LASTEXITCODE -ne 0 -or ($output -join '').Trim() -ne '1') { throw 'Fresh credential verification failed; pending file retained; diagnostics suppressed' }
        # In-place write preserves the existing bind-mounted file and ACL.
        [IO.File]::WriteAllText($path, $fresh)
        Protect-YuiSecretPath -Path $path -UserSid $sid
        Add-Content -LiteralPath $journal -Value "$environment/$kind FILE_UPDATED"
        $output = @($old | & docker exec -i $container bash -c $verify -- $role 2>&1)
        if ($LASTEXITCODE -eq 0) { throw 'Old credential unexpectedly accepted' }
        Add-Content -LiteralPath $journal -Value "$environment/$kind FRESH_LOGIN_PASS_OLD_REJECTED"
        Write-Output "ROTATED_VERIFIED: $environment/$kind (values suppressed)"
        $old = $null; $fresh = $null; $output = $null
    }
}
Write-Output 'YUI_SIX_CREDENTIAL_ROTATION_COMPLETE'
