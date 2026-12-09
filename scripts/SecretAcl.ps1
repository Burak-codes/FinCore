if (-not ('YuiNativeDacl' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class YuiNativeDacl {
    [DllImport("advapi32.dll", CharSet=CharSet.Unicode)]
    public static extern uint SetNamedSecurityInfo(string name, int kind, uint information, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);
}
'@
}
function Protect-YuiSecretPath {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$UserSid, [switch]$Directory)
    $root = [IO.Path]::GetFullPath((Join-Path (Split-Path $PSScriptRoot -Parent) '.local')) + [IO.Path]::DirectorySeparatorChar
    $target = [IO.Path]::GetFullPath($Path)
    if (-not $target.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { throw 'Secret ACL target outside project .local' }
    if ((Get-Item -LiteralPath $target -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse point refused' }
    # Modify only the existing DACL; constructing a blank descriptor can request
    # unrelated owner/audit privileges for existing Docker-mounted files.
    $acl = Get-Acl -LiteralPath $target
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($existing in @($acl.Access)) { $acl.RemoveAccessRuleSpecific($existing) }
    foreach ($sid in @($UserSid, 'S-1-5-18', 'S-1-5-32-544')) {
        $identity = [Security.Principal.SecurityIdentifier]::new($sid)
        $rule = if ($Directory) {
            [Security.AccessControl.FileSystemAccessRule]::new($identity, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
        } else { [Security.AccessControl.FileSystemAccessRule]::new($identity, 'FullControl', 'Allow') }
        $acl.AddAccessRule($rule)
    }
    # Explicit native DACL-only update; no owner/group/SACL write or privilege enabling.
    $raw = [Security.AccessControl.RawSecurityDescriptor]::new($acl.GetSecurityDescriptorSddlForm('Access'))
    $bytes = [byte[]]::new($raw.DiscretionaryAcl.BinaryLength)
    $raw.DiscretionaryAcl.GetBinaryForm($bytes, 0)
    $memory = [Runtime.InteropServices.Marshal]::AllocHGlobal($bytes.Length)
    try {
        [Runtime.InteropServices.Marshal]::Copy($bytes, 0, $memory, $bytes.Length)
        $code = [YuiNativeDacl]::SetNamedSecurityInfo($target, 1, 2147483652, [IntPtr]::Zero, [IntPtr]::Zero, $memory, [IntPtr]::Zero)
        if ($code -ne 0) { throw "DACL-only update failed, Windows error $code" }
    } finally { [Runtime.InteropServices.Marshal]::FreeHGlobal($memory) }
    # A successful native return alone does not prove host-visible DACL protection,
    # especially under filesystem virtualization. Fail before any caller writes a secret.
    $verified = Get-Acl -LiteralPath $target
    $expectedSids = @($UserSid,'S-1-5-18','S-1-5-32-544')
    if (-not $verified.AreAccessRulesProtected -or $verified.Access.Count -ne 3) {
        throw 'Secret DACL readback failed; stop before writing values and use explicitly approved host execution.'
    }
    $actualSids = @($verified.Access | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value } | Sort-Object -Unique)
    if (($actualSids -join '|') -ne (($expectedSids | Sort-Object -Unique) -join '|')) { throw 'Secret DACL must contain the exact three expected principals' }
    foreach ($entry in $verified.Access) {
        $entrySid = $entry.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value
        if ($entrySid -notin $expectedSids -or $entry.IsInherited -or $entry.AccessControlType -ne 'Allow' -or $entry.FileSystemRights -ne [Security.AccessControl.FileSystemRights]::FullControl) {
            throw 'Unexpected secret DACL principal; no secret write allowed.'
        }
        $expectedInheritance = if ($Directory) { [Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit' } else { [Security.AccessControl.InheritanceFlags]::None }
        if ($entry.InheritanceFlags -ne $expectedInheritance) { throw 'Unexpected secret DACL child inheritance flags' }
    }
}
