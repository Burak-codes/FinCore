param(
 [Parameter(Mandatory)][ValidateSet('Restore','Build','Release','PerformanceRestore','PerformanceBuild','Tests')][string]$Stage,
 [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$')][string]$RunId = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Set-Location -LiteralPath $root
$env:DOTNET_CLI_HOME=Join-Path $root '.local/dotnet'
$env:NUGET_PACKAGES=Join-Path $root '.local/nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false'
$folder=Join-Path $root ("docs/evidence/rebranding/runs/$RunId")
$null=New-Item -ItemType Directory -Path $folder -Force
$evidence=Join-Path $folder ($Stage.ToLowerInvariant()+'.json')
if(Test-Path -LiteralPath $evidence){throw 'Evidence exists; preserve it and use a new stage record.'}
$arguments=switch($Stage){
 'Restore' {@('restore','FinCore.slnx','--locked-mode','--source','https://api.nuget.org/v3/index.json','--disable-parallel','-m:1','-nr:false')}
 'Build' {@('build','FinCore.slnx','--no-restore','-m:1','-nr:false','-p:UseSharedCompilation=false')}
 'Release' {@('build','FinCore.slnx','-c','Release','--no-restore','-m:1','-nr:false','-p:UseSharedCompilation=false')}
 'PerformanceRestore' {@('restore','tools/FinCore.Performance/FinCore.Performance.csproj','--locked-mode','--source','https://api.nuget.org/v3/index.json','--disable-parallel','-m:1','-nr:false')}
 'PerformanceBuild' {@('build','tools/FinCore.Performance/FinCore.Performance.csproj','--no-restore','-m:1','-nr:false','-p:UseSharedCompilation=false')}
 'Tests' {@('test','FinCore.slnx','--no-build','--no-restore','--logger','console;verbosity=minimal','--logger','trx','--results-directory',"TestResults/rebranding-$RunId",'-m:1','-nr:false')}
}
$started=[DateTime]::UtcNow.ToString('o')
$lines=@(& dotnet @arguments 2>&1)
$code=$LASTEXITCODE
$safe=($lines|ForEach-Object ToString)-join [Environment]::NewLine
$secretFound=$false
foreach($dir in @('.local/secrets','.local/delivery/secrets')){foreach($file in Get-ChildItem (Join-Path $root $dir) -File -ErrorAction SilentlyContinue){
 $value=[IO.File]::ReadAllText($file.FullName).Trim()
 if($value.Length -ge 12 -and $safe.Contains($value)){$safe=$safe.Replace($value,'[REDACTED]');$secretFound=$true}
}}
$safe=[regex]::Replace($safe,'eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+','[REDACTED-JWT]')
$safe=$safe.Replace($root,'PROJECT_ROOT').Replace($root.Replace('\','\\'),'PROJECT_ROOT')
foreach($pair in @(@([Environment]::UserName,'LOCAL_USER'),@([Environment]::MachineName,'LOCAL_HOST'))){$safe=[regex]::Replace($safe,'(?<![A-Za-z0-9])'+[regex]::Escape($pair[0])+'(?![A-Za-z0-9])',$pair[1])}
$record=[ordered]@{Command='dotnet '+($arguments -join ' ');StartedUtc=$started;ExitCode=$code;Output=$safe;SecretMatches=$secretFound}
[IO.File]::WriteAllText($evidence,($record|ConvertTo-Json -Depth 4),[Text.UTF8Encoding]::new($false))
Write-Output $safe
if($secretFound -or $safe.Contains('[REDACTED-JWT]')){throw 'Sensitive output detected; sanitized evidence retained.'}
exit $code
