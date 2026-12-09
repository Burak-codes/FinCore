$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SecretAcl.ps1')
$root = Split-Path $PSScriptRoot -Parent
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
foreach ($relative in @('.local/delivery','.local/delivery/secrets')) {
    $directory = Join-Path $root $relative
    $null = New-Item -ItemType Directory -Path $directory -Force
    Protect-YuiSecretPath -Path $directory -UserSid $sid -Directory
}
function RandomHex([int]$length) {
    $bytes = New-Object byte[] $length
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return -join ($bytes | ForEach-Object { $_.ToString('x2') })
}
$values = @{
    'db-admin' = (RandomHex 32)
    'db-migration' = (RandomHex 32)
    'delivery-runtime' = (RandomHex 32)
    'delivery-jwt-key' = (RandomHex 64)
    'delivery-admin-login' = 'admin-' + [Guid]::NewGuid().ToString('N')
    'delivery-admin-password' = 'Aa1!' + (RandomHex 24)
}
foreach ($name in $values.Keys) {
    $path = Join-Path $directory $name
    if (Test-Path -LiteralPath $path) {
        Protect-YuiSecretPath -Path $path -UserSid $sid
        continue # Verify/narrow ACL, never rotate/overwrite.
    }
    $stream = [IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $bytes = [Text.Encoding]::UTF8.GetBytes($values[$name]); $stream.Write($bytes,0,$bytes.Length) }
    finally { $stream.Dispose() }
    Protect-YuiSecretPath -Path $path -UserSid $sid
}
$values = $null
Write-Output 'DELIVERY_SECRETS_READY: protected files; no values printed; existing files preserved'
