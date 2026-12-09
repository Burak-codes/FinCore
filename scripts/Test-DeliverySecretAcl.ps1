$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$allowed = @([Security.Principal.WindowsIdentity]::GetCurrent().User.Value,'S-1-5-18','S-1-5-32-544')
$paths = @((Join-Path $root '.local/delivery'),(Join-Path $root '.local/delivery/secrets'))
$paths += @(Get-ChildItem -LiteralPath (Join-Path $root '.local/delivery/secrets') -File | ForEach-Object FullName)
$rows = @()
foreach ($path in $paths) {
    $item = Get-Item -LiteralPath $path
    $acl = Get-Acl -LiteralPath $path
    $pass = $acl.AreAccessRulesProtected -and -not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -and $acl.Access.Count -eq 3
    $actual = @($acl.Access | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value } | Sort-Object -Unique)
    $pass = $pass -and (($actual -join '|') -eq (($allowed | Sort-Object -Unique) -join '|'))
    foreach ($rule in $acl.Access) {
        $sid = $rule.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value
        $pass = $pass -and $sid -in $allowed -and $rule.AccessControlType -eq 'Allow' -and -not $rule.IsInherited -and $rule.FileSystemRights -eq [Security.AccessControl.FileSystemRights]::FullControl
        $expectedFlags = if ($item.PSIsContainer) { [Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit' } else { [Security.AccessControl.InheritanceFlags]::None }
        $pass = $pass -and $rule.InheritanceFlags -eq $expectedFlags
    }
    $rows += [pscustomobject]@{Path=[IO.Path]::GetRelativePath($root,$path).Replace('\','/');Protected=$acl.AreAccessRulesProtected;ExplicitAllowCount=$acl.Access.Count;Allowlist='current user,SYSTEM,Administrators';Passed=[bool]$pass}
}
$passed = @($rows | Where-Object { -not $_.Passed }).Count -eq 0 -and $rows.Count -eq 8
$report = [pscustomobject]@{Command='scripts/Test-DeliverySecretAcl.ps1 (metadata only, secret contents not read)';Utc=[DateTime]::UtcNow.ToString('o');Passed=$passed;Paths=$rows}
[IO.File]::WriteAllText((Join-Path $root 'docs/evidence/rebranding/delivery/secret-acl.json'),($report | ConvertTo-Json -Depth 6))
if (-not $passed) { throw 'Delivery secret ACL verification failed' }
Write-Output 'DELIVERY_ACL_PASS:2directories/6files; protected current-user/SYSTEM/Administrators allowlist only'
