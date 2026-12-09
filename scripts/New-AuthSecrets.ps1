$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SecretAcl.ps1')
$root = Split-Path $PSScriptRoot -Parent
$directory = Join-Path $root '.local/secrets'
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
Protect-YuiSecretPath -Path $directory -UserSid $sid -Directory
foreach ($environment in @('dev','test')) {
    $values = @{
        'jwt-key' = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(64))
        'admin-login' = 'admin-' + [Guid]::NewGuid().ToString('N')
        'admin-password' = 'Aa1!' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
    }
    foreach ($name in $values.Keys) {
        $path = Join-Path $directory "$environment-$name"
        if (-not (Test-Path -LiteralPath $path)) { [IO.File]::WriteAllText($path, $values[$name]) }
        Protect-YuiSecretPath -Path $path -UserSid $sid
    }
}
Write-Output 'Local authentication configuration prepared; values suppressed; existing values preserved.'

