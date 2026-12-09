param([Parameter(Mandatory)][ValidateSet('baseline-restore','baseline-build','baseline-tests','final-restore','final-build','final-tests','verified-build','verified-tests')][string]$Stage)
throw 'Historical evidence workflow is frozen. Use Invoke-RebrandingVerification.ps1 for current checks; export requires a separately approved current delivery scope.'
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location -LiteralPath $root
$env:DOTNET_CLI_HOME = Join-Path $root '.local/dotnet'
$env:NUGET_PACKAGES = Join-Path $root '.local/nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$folder = Join-Path $root 'docs/evidence/task010'
$null = New-Item -ItemType Directory -Path $folder -Force
$phase = $Stage.Split('-')[0]
$arguments = switch ($Stage.Split('-')[1]) {
    'restore' { @('restore','FinCore.slnx','--locked-mode','--source','https://api.nuget.org/v3/index.json','--disable-parallel','-m:1','-nr:false') }
    'build' { @('build','FinCore.slnx','--no-restore','-m:1','-nr:false','-p:UseSharedCompilation=false') }
    'tests' { @('test','FinCore.slnx','--no-build','--no-restore','--logger','console;verbosity=normal','--logger','trx','--results-directory',"TestResults/task010-$phase",'-m:1','-nr:false') }
}
$started = [DateTime]::UtcNow.ToString('o')
$output = @(& dotnet @arguments 2>&1)
$code = $LASTEXITCODE
$safe = ($output | ForEach-Object { $_.ToString() }) -join [Environment]::NewLine
foreach ($file in Get-ChildItem -LiteralPath (Join-Path $root '.local/secrets') -File -ErrorAction SilentlyContinue) {
    $value = [IO.File]::ReadAllText($file.FullName).Trim()
    if ($value.Length -ge 12) { $safe = $safe.Replace($value,'[REDACTED]') }
}
$safe = [regex]::Replace($safe,'eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+','[REDACTED-JWT]')
$safe = $safe.Replace($root,'<project-root>')
$record = "Command: dotnet $($arguments -join ' ')`nStartedUtc: $started`nExitCode: $code`n$safe`n"
[IO.File]::WriteAllText((Join-Path $folder "$Stage.txt"),$record)
Write-Output $record
if ($code -ne 0) { exit $code }
