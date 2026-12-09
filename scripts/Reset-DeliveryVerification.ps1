param([switch]$Execute)
. (Join-Path $PSScriptRoot 'Delivery.Common.ps1')
$project = 'yui-delivery-verify'
$names = @('yui-delivery-api','yui-delivery-bootstrap','yui-delivery-postgres')
$approvedPlan = if ($Execute) { Get-Content -LiteralPath (Join-Path $deliveryEvidence 'reset-plan.json') -Raw | ConvertFrom-Json } else { $null }
$containers = @()
foreach ($name in $names) {
    $result = Invoke-YuiDeliveryDocker -Stage ("reset-inspect-"+$name) -Arguments @('inspect',$name)
    $item = @($result.Output | ConvertFrom-Json)[0]
    if ($item.Name -ne ('/'+$name) -or $item.Config.Labels.'com.docker.compose.project' -ne $project) { throw 'Cleanup container target/label mismatch' }
    $containers += [pscustomobject]@{Name=$name;Id=$item.Id;Project=$project}
}
if ($Execute) {
    foreach ($current in $containers) {
        $approved = @($approvedPlan.Containers | Where-Object Name -eq $current.Name)
        if ($approved.Count -ne 1 -or $approved[0].Id -ne $current.Id) { throw 'Container identity changed since human-reviewed cleanup plan' }
    }
}
$volume = Invoke-YuiDeliveryDocker -Stage reset-inspect-volume -Arguments @('volume','inspect','yui-delivery-verify_data')
$v = @($volume.Output | ConvertFrom-Json)[0]
if ($v.Name -ne 'yui-delivery-verify_data' -or $v.Labels.'com.docker.compose.project' -ne $project) { throw 'Cleanup volume target/label mismatch' }
$network = Invoke-YuiDeliveryDocker -Stage reset-inspect-network -Arguments @('network','inspect','yui-delivery-verify_net')
$n = @($network.Output | ConvertFrom-Json)[0]
if ($n.Name -ne 'yui-delivery-verify_net' -or $n.Labels.'com.docker.compose.project' -ne $project) { throw 'Cleanup network target/label mismatch' }
$attachments = Invoke-YuiDeliveryDocker -Stage reset-inspect-volume-users -Arguments @('ps','-a','--filter','volume=yui-delivery-verify_data','--format','{{.Names}}')
if ($attachments.Output.Trim() -ne 'yui-delivery-postgres') { throw 'Unexpected volume attachment; cleanup refused' }
foreach ($attached in $n.Containers.PSObject.Properties.Value) { if ($attached.Name -notin $names) { throw 'Unexpected network attachment' } }
$secretDirectory = [IO.Path]::GetFullPath((Join-Path $deliveryRoot '.local/delivery/secrets'))
if ((Get-Item -LiteralPath $secretDirectory).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Secret cleanup directory reparse point refused' }
$files = @('db-admin','db-migration','delivery-runtime','delivery-jwt-key','delivery-admin-login','delivery-admin-password') | ForEach-Object {
    $path = [IO.Path]::GetFullPath((Join-Path $secretDirectory $_))
    if (-not $path.StartsWith($secretDirectory+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Secret cleanup path outside expected directory' }
    $item = Get-Item -LiteralPath $path
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Secret cleanup reparse point refused' }
    $path
}
$plan = [pscustomobject]@{InspectedUtc=[DateTime]::UtcNow.ToString('o');Executed=$false;Containers=$containers;Network=$n.Name;Volume=$v.Name;SecretFiles=@($files | ForEach-Object { [IO.Path]::GetRelativePath($deliveryRoot,$_) });Preserved='all INALLM and existing yui_dev/yui_test containers/networks/volumes/credentials and100kfixture; local image/cache/evidence retained'}
[IO.File]::WriteAllText((Join-Path $deliveryEvidence 'reset-plan.json'),($plan | ConvertTo-Json -Depth 6))
if (-not $Execute) { $plan | ConvertTo-Json -Depth 6; return }
# Execute only after separate human approval of this exact inspected disposable scope.
$null = Invoke-YuiDeliveryDocker -Stage reset-stop -Arguments @('stop','yui-delivery-api','yui-delivery-postgres')
$null = Invoke-YuiDeliveryDocker -Stage reset-containers -Arguments (@('rm')+@($containers | ForEach-Object Id))
$null = Invoke-YuiDeliveryDocker -Stage reset-network -Arguments @('network','rm',$n.Name)
$null = Invoke-YuiDeliveryDocker -Stage reset-volume -Arguments @('volume','rm',$v.Name)
foreach ($path in $files) { Remove-Item -LiteralPath $path } # six checked leaves only; never recursive
$plan.Executed = $true
[IO.File]::WriteAllText((Join-Path $deliveryEvidence 'reset-executed.json'),($plan | ConvertTo-Json -Depth 6))
Write-Output 'ONLY_APPROVED_DISPOSABLE_DELIVERY_RESOURCES_AND_SIX_SYNTHETIC_FILES_REMOVED'
