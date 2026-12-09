param([string]$ReuseFolder)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if ($ReuseFolder) {
    $ReuseFolder = [IO.Path]::GetFullPath($ReuseFolder)
    $allowed = [IO.Path]::GetFullPath((Join-Path $root 'TestResults/task008-performance')) + [IO.Path]::DirectorySeparatorChar
    if (-not $ReuseFolder.StartsWith($allowed,[StringComparison]::OrdinalIgnoreCase) -or -not (Test-Path -LiteralPath (Join-Path $ReuseFolder 'seed.json'))) { throw 'Invalid reuse evidence directory' }
}
if (@(Get-NetTCPConnection -State Listen | Where-Object LocalPort -eq 5080).Count) { throw 'Port5080 occupied; refusing launch' }
$names = @('Yui__Environment','Yui__Root','Yui__PoolMaximum','Finance__LockTimeoutSeconds','Finance__CommandTimeoutSeconds','Finance__RequestsPerMinute','ASPNETCORE_ENVIRONMENT')
$previous = @{}
foreach ($name in $names) { $previous[$name] = [Environment]::GetEnvironmentVariable($name,'Process') }
$directory = Join-Path $root ('TestResults/task008-server/' + [DateTime]::UtcNow.ToString('yyyyMMddHHmmss'))
$null = New-Item -ItemType Directory -Path $directory -Force
$server = $null
try {
    $env:Yui__Environment = 'test'; $env:Yui__Root = $root; $env:Yui__PoolMaximum = '32'
    $env:Finance__LockTimeoutSeconds = '30'; $env:Finance__CommandTimeoutSeconds = '60'; $env:Finance__RequestsPerMinute = '1000'
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $dll = Join-Path $root 'src/FinCore.Api/bin/Debug/net10.0/FinCore.Api.dll'
    $server = Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList @(('"'+$dll+'"'),'--urls','http://127.0.0.1:5080') -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $directory 'stdout.log') -RedirectStandardError (Join-Path $directory 'stderr.log')
    $ready = $false
    for ($i=0; $i -lt 30; $i++) {
        if ($server.HasExited) { throw 'Benchmark API exited; inspect local sanitized diagnostics' }
        try { $null = Invoke-RestMethod 'http://127.0.0.1:5080/api/v1/health/ready' -TimeoutSec 4; $ready=$true; break } catch { Start-Sleep -Seconds 1 }
    }
    if (-not $ready) { throw 'Benchmark API not ready' }
    if ($ReuseFolder) { & dotnet (Join-Path $root 'tools/FinCore.Performance/bin/Debug/net10.0/FinCore.Performance.dll') $root $ReuseFolder }
    else { & dotnet (Join-Path $root 'tools/FinCore.Performance/bin/Debug/net10.0/FinCore.Performance.dll') $root }
    if ($LASTEXITCODE -ne 0) { throw 'Benchmark failed; preserve all evidence and committed synthetic data' }
    $server.Refresh()
    [pscustomobject]@{ApiCpuSeconds=$server.TotalProcessorTime.TotalSeconds; ApiWorkingSetBytes=$server.WorkingSet64; ApiPeakWorkingSetBytes=$server.PeakWorkingSet64} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $directory 'api-process.json')
}
finally {
    if ($server -and -not $server.HasExited) { $server.Kill(); $server.WaitForExit() }
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name,$previous[$name],'Process') }
}
