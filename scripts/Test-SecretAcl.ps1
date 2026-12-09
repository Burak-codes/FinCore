$ErrorActionPreference = 'Stop'
$canary = Join-Path (Split-Path $PSScriptRoot -Parent) '.local/acl-canary/synthetic-secret'
# Restricted token uses BUILTIN\Users as restricting SID. It must pass both the
# ordinary token ACL check and the restricting-SID ACL check. No OS accounts change.
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
public static class YuiAclCanary {
  [StructLayout(LayoutKind.Sequential)] struct SidAndAttributes { public IntPtr Sid; public uint Attributes; }
  [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
  [DllImport("advapi32.dll", SetLastError=true)] static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);
  [DllImport("advapi32.dll", SetLastError=true)] static extern bool CreateRestrictedToken(SafeAccessTokenHandle token, uint flags, uint disabledCount, IntPtr disabled, uint deletedCount, IntPtr deleted, uint restrictedCount, ref SidAndAttributes restricted, out SafeAccessTokenHandle result);
  public static bool Denied(string path) {
    if (!OpenProcessToken(GetCurrentProcess(), 0xE, out var original)) throw new InvalidOperationException("OpenProcessToken failed");
    using (original) {
      var sid = new SecurityIdentifier("S-1-5-32-545"); var bytes = new byte[sid.BinaryLength]; sid.GetBinaryForm(bytes,0);
      var memory = Marshal.AllocHGlobal(bytes.Length);
      try {
        Marshal.Copy(bytes,0,memory,bytes.Length); var restriction = new SidAndAttributes { Sid=memory, Attributes=0 };
        if (!CreateRestrictedToken(original,0,0,IntPtr.Zero,0,IntPtr.Zero,1,ref restriction,out var restricted)) throw new InvalidOperationException("CreateRestrictedToken failed");
        using (restricted) {
          return WindowsIdentity.RunImpersonated(restricted, () => {
            try { using (var stream=File.OpenRead(path)) { return false; } }
            catch (UnauthorizedAccessException) { return true; }
          });
        }
      } finally { Marshal.FreeHGlobal(memory); }
    }
  }
}
'@
if (-not [YuiAclCanary]::Denied($canary)) { throw 'Unauthorized restricted-token canary access was allowed' }
Write-Output 'UNAUTHORIZED_RESTRICTED_TOKEN_CANARY_DENIED'
