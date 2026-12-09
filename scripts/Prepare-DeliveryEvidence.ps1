throw 'Historical evidence workflow is frozen. Use Invoke-RebrandingVerification.ps1 for current checks; export requires a separately approved current delivery scope.'
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$output = Join-Path $root 'docs/evidence/task010'
$null = New-Item -ItemType Directory -Path $output -Force
$sets = @{}
$counts = @()
foreach ($stage in @('baseline','final')) {
    $names = @()
    $sourceStage = if ($stage -eq 'final' -and (Test-Path -LiteralPath (Join-Path $root 'TestResults/task010-verified'))) { 'verified' } else { $stage }
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $root "TestResults/task010-$sourceStage") -Filter *.trx) {
        [xml]$xml = [IO.File]::ReadAllText($file.FullName)
        $manager = [Xml.XmlNamespaceManager]::new($xml.NameTable)
        $manager.AddNamespace('t',$xml.DocumentElement.NamespaceURI)
        $results = @($xml.SelectNodes('//t:UnitTestResult',$manager))
        $c = $xml.SelectSingleNode('//t:Counters',$manager)
        if ($results.Count -eq 0 -or @($results | Where-Object outcome -ne 'Passed').Count -or [int]$c.total -ne $results.Count -or [int]$c.executed -ne $results.Count -or [int]$c.passed -ne $results.Count -or [int]$c.failed -or [int]$c.notExecuted -or [int]$c.timeout -or [int]$c.aborted) { throw 'Nonpassing or inconsistent TRX counters' }
        $names += @($results | ForEach-Object testName)
        $type = if ($results.Count -gt 100) { 'integration' } else { 'unit' }
        # Sanitized copy only; original recorded TRX is never changed.
        $safe = $xml.OuterXml.Replace($root,'PROJECT_ROOT').Replace($root.Replace('\','\\'),'PROJECT_ROOT')
        $encodedRoot = [Text.Json.JsonSerializer]::Serialize($root,[type][string],[Text.Json.JsonSerializerOptions]::new()).Trim('"')
        $safe = $safe.Replace($encodedRoot,'PROJECT_ROOT')
        $safe = $safe.Replace(('computerName="'+[Environment]::MachineName+'"'),'computerName="local-verification"')
        $safe = $safe.Replace(([Environment]::UserName+'@'+[Environment]::MachineName),'local-verification')
        foreach ($directory in @('.local/secrets','.local/delivery/secrets')) {
            foreach ($secretFile in Get-ChildItem -LiteralPath (Join-Path $root $directory) -File -ErrorAction SilentlyContinue) {
                $value = [IO.File]::ReadAllText($secretFile.FullName).Trim()
                if ($value.Length -ge 12 -and $safe.Contains($value)) { throw 'Known credential in TRX; stop before export' }
            }
        }
        if ($safe -match 'eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+') { throw 'Literal JWT in TRX' }
        [xml]$validated = $safe
        $target = Join-Path $output "$stage-$type.trx"
        [IO.File]::WriteAllText($target,$validated.OuterXml)
        $counts += [pscustomobject]@{Stage=$stage;Type=$type;Total=$results.Count;Executed=$results.Count;Passed=$results.Count;Failed=0;Skipped=0;Sha256=(Get-FileHash -LiteralPath $target).Hash}
    }
    $sets[$stage]=$names
}
$missing = @($sets['baseline'] | Where-Object { $_ -notin $sets['final'] })
if ($sets['baseline'].Count -ne 236 -or $sets['final'].Count -ne 242 -or $missing.Count) { throw 'Expected236 baseline names preserved in242 final cases' }
$report = [pscustomobject]@{Passed=$true;Command='scripts/Prepare-DeliveryEvidence.ps1';Baseline=236;Final=242;UniqueFinal=@($sets['final'] | Sort-Object -Unique).Count;MissingBaseline=$missing;Trx=$counts;Sanitization='Project path and host metadata normalized in copies only; raw originals retained under ignored TestResults'}
[IO.File]::WriteAllText((Join-Path $output 'test-verification.json'),($report | ConvertTo-Json -Depth 8))
Write-Output 'DELIVERY_TRX_PASS: baseline236,final242; all baseline names preserved; sanitized copies prepared'
