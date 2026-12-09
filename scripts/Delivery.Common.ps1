$ErrorActionPreference = 'Stop'
$deliveryRoot = Split-Path $PSScriptRoot -Parent
$deliveryEvidence = Join-Path $deliveryRoot 'docs/evidence/rebranding/delivery'
$null = New-Item -ItemType Directory -Path $deliveryEvidence -Force
function Invoke-YuiDeliveryDocker {
    param([string]$Stage, [string[]]$Arguments, [switch]$AllowFailure, [switch]$PrivateOutput)
    if (Test-Path -LiteralPath (Join-Path $deliveryEvidence ($Stage+'.json'))) { throw 'Evidence stage exists; refusing overwrite before Docker execution.' }
    $started = [DateTime]::UtcNow.ToString('o')
    $lines = @(& docker @Arguments 2>&1)
    $code = $LASTEXITCODE
    $text = ($lines | ForEach-Object ToString) -join [Environment]::NewLine
    $safe = $text
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $deliveryRoot '.local/delivery/secrets') -File -ErrorAction SilentlyContinue) {
        $value = [IO.File]::ReadAllText($file.FullName).Trim()
        if ($value.Length -ge 12) { $safe = $safe.Replace($value,'[REDACTED]') }
    }
    $safe = [regex]::Replace($safe,'eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+','[REDACTED-JWT]')
    $safe = $safe.Replace($deliveryRoot,'<project-root>').Replace($deliveryRoot.Replace('\','\\'),'<project-root>')
    $record = [pscustomobject]@{Command=('docker '+($Arguments -join ' '));StartedUtc=$started;ExitCode=$code;Output=$(if($PrivateOutput){'[PRIVATE RESULT OMITTED; compared in memory only]'}else{$safe})}
    [IO.File]::WriteAllText((Join-Path $deliveryEvidence ($Stage+'.json')),($record | ConvertTo-Json -Depth 5))
    Write-Host "$Stage exit=$code"
    if ($safe.Contains('[REDACTED]') -or $safe.Contains('[REDACTED-JWT]')) { throw 'Secret detected in captured output; sanitized evidence retained; stop for investigation' }
    if ($code -ne 0 -and -not $AllowFailure) { throw "Delivery Docker step failed: $Stage (sanitized evidence retained)" }
    return [pscustomobject]@{ExitCode=$code;Output=$text}
}
