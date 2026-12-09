$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SecretAcl.ps1')
$userSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$root = Split-Path $PSScriptRoot -Parent
$directory = Join-Path $root '.local/secrets'
$null = New-Item -ItemType Directory -Path $directory -Force
Protect-YuiSecretPath -Path $directory -UserSid $userSid -Directory
# Existing values are never read or rotated by this script.
foreach ($file in Get-ChildItem -LiteralPath $directory -File) {
    Protect-YuiSecretPath -Path $file.FullName -UserSid $userSid
}
foreach ($environment in @('dev','test')) {
    foreach ($role in @('admin','migration','runtime')) {
        $path = Join-Path $directory "$environment-$role"
        if (-not (Test-Path -LiteralPath $path)) {
            $secret = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
            [IO.File]::WriteAllText($path, $secret)
            Protect-YuiSecretPath -Path $path -UserSid $userSid
        }
    }
}
Write-Output 'YUI local secret files ready; values suppressed; existing files preserved.'
