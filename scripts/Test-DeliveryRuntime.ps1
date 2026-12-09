. (Join-Path $PSScriptRoot 'Delivery.Common.ps1')
Set-Location -LiteralPath $deliveryRoot
function Require([bool]$condition,[string]$reason) { if (-not $condition) { throw "Runtime verification failed: $reason" } }
$inspect = Invoke-YuiDeliveryDocker -Stage inspect-api -Arguments @('inspect','yui-delivery-api')
$container = @($inspect.Output | ConvertFrom-Json)[0]
Require ($container.State.Running -and $container.State.Health.Status -eq 'healthy') 'API is running and healthy'
Require ($container.Config.User -eq '1654:1654' -and $container.HostConfig.ReadonlyRootfs) 'nonroot and readonly root'
Require ($container.HostConfig.CapDrop -contains 'ALL') 'capabilities dropped'
Require ($container.HostConfig.SecurityOpt -contains 'no-new-privileges:true') 'no-new-privileges'
Require ($container.HostConfig.PortBindings.'8080/tcp'[0].HostIp -eq '127.0.0.1' -and $container.HostConfig.PortBindings.'8080/tcp'[0].HostPort -eq '5081') 'only approved loopback port'
$secretMounts = @($container.Mounts | Where-Object Destination -like '/app/.local/secrets/*')
Require ($secretMounts.Count -eq 2 -and @($secretMounts | Where-Object RW).Count -eq 0) 'API has only two readonly secret files'
Require (@($secretMounts | Where-Object Destination -match 'admin|migration').Count -eq 0) 'API has no admin/migration secret'
$image = Invoke-YuiDeliveryDocker -Stage inspect-image -Arguments @('image','inspect','yui-delivery:task010')
$metadata = @($image.Output | ConvertFrom-Json)[0]
Require ($metadata.Os -eq 'linux' -and $metadata.Architecture -eq 'amd64') 'actual Linux image'
$identity = Invoke-YuiDeliveryDocker -Stage runtime-user -Arguments @('exec','yui-delivery-api','id')
Require ($identity.Output -match 'uid=1654' -and $identity.Output -match 'gid=1654') 'actual runtime uid/gid'
$sdk = Invoke-YuiDeliveryDocker -Stage runtime-sdk -Arguments @('exec','yui-delivery-api','dotnet','--list-sdks')
Require ([string]::IsNullOrWhiteSpace($sdk.Output)) 'final runtime has no SDK'
$runtimes = Invoke-YuiDeliveryDocker -Stage runtime-versions -Arguments @('exec','yui-delivery-api','dotnet','--list-runtimes')
Require ($runtimes.Output -match 'Microsoft.AspNetCore.App 10.0.15' -and $runtimes.Output -match 'Microsoft.NETCore.App 10.0.15') 'actual ASP.NET and .NET runtime versions'
$runtime = Invoke-YuiDeliveryDocker -Stage runtime-info -Arguments @('exec','yui-delivery-api','dotnet','FinCore.Api.dll','--runtime-info')
$info = $runtime.Output | ConvertFrom-Json
Require ($info.linux -and $info.culture -eq 'tr-TR' -and $info.localTimezone -eq 'UTC' -and $info.reportingTimezone -eq 'Europe/Istanbul') 'actual Linux culture and report timezone independent of server UTC'
$expectedMidnight = [DateTimeOffset]::new(2023,12,31,21,0,0,[TimeSpan]::Zero)
Require (([DateTimeOffset]$info.istanbulMidnightUtc).UtcDateTime -eq $expectedMidnight.UtcDateTime) 'Istanbul midnight converts to prior UTC day'
$null = Invoke-YuiDeliveryDocker -Stage image-history -Arguments @('history','--no-trunc','--format','{{json .}}','yui-delivery:task010')
$null = Invoke-YuiDeliveryDocker -Stage compose-existing-config -Arguments @('compose','--file','compose.yaml','config','--quiet')
$null = Invoke-YuiDeliveryDocker -Stage compose-final-config -Arguments @('compose','--file','compose.delivery.yaml','config','--quiet')
$dbInspect = Invoke-YuiDeliveryDocker -Stage inspect-delivery-db -Arguments @('inspect','yui-delivery-postgres')
$db = @($dbInspect.Output | ConvertFrom-Json)[0]
Require (@($db.HostConfig.PortBindings.PSObject.Properties).Count -eq 0) 'delivery database has no published host ports'
Require ($db.Config.Labels.'com.docker.compose.project' -eq 'yui-delivery-verify') 'delivery project isolation'
$hashRead = @'
set -euo pipefail
[ "$POSTGRES_DB" = yui_delivery ] || exit 2
export PGPASSWORD="$(cat /run/secrets/runtime)"
exec psql -X -q -At -h 127.0.0.1 -U yui_delivery_runtime -d yui_delivery -c 'SELECT u."PasswordHash" FROM yui."AspNetUsers" u JOIN yui."AspNetUserRoles" m ON m."UserId"=u."Id" JOIN yui."AspNetRoles" r ON r."Id"=m."RoleId" WHERE r."Name"=$$Admin$$'
'@
$before = Invoke-YuiDeliveryDocker -Stage bootstrap-private-before -PrivateOutput -Arguments @('exec','yui-delivery-postgres','bash','-c',$hashRead)
$null = Invoke-YuiDeliveryDocker -Stage bootstrap-repeat-verified -Arguments @('start','-a','yui-delivery-bootstrap')
$bootstrapState = Invoke-YuiDeliveryDocker -Stage bootstrap-exit -Arguments @('inspect','--format','{{.State.ExitCode}}','yui-delivery-bootstrap')
Require ($bootstrapState.Output.Trim() -eq '0') 'repeat bootstrap exit0'
$after = Invoke-YuiDeliveryDocker -Stage bootstrap-private-after -PrivateOutput -Arguments @('exec','yui-delivery-postgres','bash','-c',$hashRead)
Require ($before.Output.Trim().Length -gt 50 -and $before.Output -eq $after.Output) 'repeat bootstrap does not reset/hash password'
$missing = Invoke-YuiDeliveryDocker -Stage bootstrap-missing-config -AllowFailure -Arguments @('exec','yui-delivery-api','dotnet','FinCore.Api.dll','--bootstrap-admin')
Require ($missing.ExitCode -ne 0) 'API cannot bootstrap without admin credential mounts'
$null = Invoke-YuiDeliveryDocker -Stage runtime-logs -Arguments @('logs','yui-delivery-api')
$null = Invoke-YuiDeliveryDocker -Stage save-image -Arguments @('image','save','--output','.local/delivery/image.tar','yui-delivery:task010')
$report = [pscustomobject]@{Passed=$true;ImageId=$metadata.Id;Linux=$info;User=$identity.Output.Trim();SdkAbsent=$true;RuntimeSecretsOnly=$true;BootstrapRepeatHashUnchanged=$true;BootstrapMissingSecretsRejected=$true;NoPublishedDatabasePort=$true;LogsKnownSecretScan='PASS';ImageContentScan='Run scripts/Test-DeliveryImage.cjs next'}
[IO.File]::WriteAllText((Join-Path $deliveryEvidence 'runtime-summary.json'),($report | ConvertTo-Json -Depth 7))
Write-Output 'DELIVERY_RUNTIME_PASS: actual Linux/nonroot/noSDK, health, mounts, culture/timezone, bootstrap positive/repeat/negative; image saved for content scan'
