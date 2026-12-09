param([Parameter(Mandatory)][ValidateSet('Images','Build','Provision','Bootstrap','BootstrapRepeat','Start')][string]$Action)
. (Join-Path $PSScriptRoot 'Delivery.Common.ps1')
Set-Location -LiteralPath $deliveryRoot
$compose = @('compose','--project-name','yui-delivery-verify','--file','compose.delivery.yaml')
switch ($Action) {
    'Images' {
        foreach ($pair in @(@('sdk','mcr.microsoft.com/dotnet/sdk:10.0.404'),@('runtime','mcr.microsoft.com/dotnet/aspnet:10.0.15'))) {
            $null = Invoke-YuiDeliveryDocker -Stage ('manifest-'+$pair[0]) -Arguments @('buildx','imagetools','inspect',$pair[1])
        }
        $null = Invoke-YuiDeliveryDocker -Stage engine -Arguments @('version','--format','{{json .Server}}')
    }
    'Build' {
        $null = Invoke-YuiDeliveryDocker -Stage compose-delivery-config -Arguments ($compose+@('config','--quiet'))
        $null = Invoke-YuiDeliveryDocker -Stage image-build -Arguments ($compose+@('build','--progress=plain','api'))
    }
    'Provision' {
        # Named resources must be genuinely new. Never attach an existing volume.
        $containers = Invoke-YuiDeliveryDocker -Stage preflight-containers -Arguments @('container','ls','-a','--format','{{.Names}}')
        if ($containers.Output -split '\r?\n' | Where-Object { $_ -in @('yui-delivery-postgres','yui-delivery-api','yui-delivery-bootstrap') }) { throw 'Delivery container name already exists; inspect, do not reset' }
        $volumes = Invoke-YuiDeliveryDocker -Stage preflight-volumes -Arguments @('volume','ls','--format','{{.Name}}')
        if (($volumes.Output -split '\r?\n') -contains 'yui-delivery-verify_data') { throw 'Delivery volume exists; refusing nonempty verification target' }
        $networks = Invoke-YuiDeliveryDocker -Stage preflight-networks -Arguments @('network','ls','--format','{{.Name}}')
        if (($networks.Output -split '\r?\n') -contains 'yui-delivery-verify_net') { throw 'Delivery network already exists' }
        $null = Invoke-YuiDeliveryDocker -Stage provision -Arguments ($compose+@('up','-d','--no-deps','--wait','--wait-timeout','120','delivery-db'))
    }
    'Bootstrap' {
        $null = Invoke-YuiDeliveryDocker -Stage bootstrap-first -Arguments ($compose+@('run','--no-deps','--name','yui-delivery-bootstrap','bootstrap'))
    }
    'BootstrapRepeat' {
        $null = Invoke-YuiDeliveryDocker -Stage bootstrap-repeat -Arguments @('start','-a','yui-delivery-bootstrap')
        $state = Invoke-YuiDeliveryDocker -Stage bootstrap-repeat-exit -Arguments @('inspect','--format','{{.State.ExitCode}}','yui-delivery-bootstrap')
        if ($state.Output.Trim() -ne '0') { throw 'Repeated bootstrap process failed' }
    }
    'Start' {
        if (Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object LocalPort -eq 5081) { throw 'Port5081 occupied; stop, do not choose another port' }
        $null = Invoke-YuiDeliveryDocker -Stage start-api -Arguments ($compose+@('up','-d','--no-deps','--wait','--wait-timeout','120','api'))
    }
}
