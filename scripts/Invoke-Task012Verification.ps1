param([ValidateSet('restore','build','release','targeted','regression')][string]$Stage)
throw 'Historical evidence workflow is frozen. Use Invoke-RebrandingVerification.ps1 for current checks; export requires a separately approved current delivery scope.'
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Set-Location $root
$env:DOTNET_CLI_HOME=Join-Path $root '.local/dotnet'
$env:NUGET_PACKAGES=Join-Path $root '.local/nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false'
$folder=Join-Path $root 'docs/evidence/task012'
$null=New-Item -ItemType Directory -Path $folder -Force
$arguments=if($Stage -eq 'restore'){@('restore','FinCore.slnx','--locked-mode','--source','https://api.nuget.org/v3/index.json','--disable-parallel','-m:1','-nr:false')}elseif($Stage -eq 'release'){@('build','FinCore.slnx','-c','Release','--no-restore','-m:1','-nr:false','-p:UseSharedCompilation=false')}elseif($Stage -eq 'build'){@('build','FinCore.slnx','--no-restore','-m:1','-nr:false','-p:UseSharedCompilation=false')}else{
    $a=@('test','FinCore.slnx','--no-build','--no-restore','--logger','console;verbosity=minimal','--logger','trx','--results-directory',"TestResults/task012-$Stage",'-m:1','-nr:false')
    if($Stage -eq 'targeted'){$a+=@('--filter','Category=OpenApi')}
    $a
}
$lines=@(& dotnet @arguments 2>&1)
$code=$LASTEXITCODE
$safe=($lines|ForEach-Object ToString)-join [Environment]::NewLine
$safe=$safe.Replace($root,'PROJECT_ROOT')
foreach($dir in @('.local/secrets','.local/delivery/secrets')){
    foreach($file in Get-ChildItem (Join-Path $root $dir) -File -ErrorAction SilentlyContinue){
        $value=[IO.File]::ReadAllText($file.FullName).Trim()
        if($value.Length -ge 12){$safe=$safe.Replace($value,'[REDACTED]')}
    }
}
$safe=[regex]::Replace($safe,'eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+','[REDACTED-JWT]')
[IO.File]::WriteAllText((Join-Path $folder "$Stage.txt"),("Command: dotnet "+($arguments -join ' ')+[Environment]::NewLine+"ExitCode: $code"+[Environment]::NewLine+$safe))
Write-Output $safe
exit $code
