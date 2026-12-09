param([switch]$PlanOnly,[ValidateSet('task010','task012')][string]$Edition='task010')
throw 'Historical evidence workflow is frozen. Use Invoke-RebrandingVerification.ps1 for current checks; export requires a separately approved current delivery scope.'
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
$evidence = Join-Path $root ("docs/evidence/"+$Edition)
$filename=if($Edition -eq 'task012'){'YUI-Financial-Transaction-System-Final-v2.zip'}else{'YUI-Financial-Transaction-System-Final.zip'}
$destination = Join-Path (Split-Path $root -Parent) $filename
$rootFiles = @('.dockerignore','.env.example','.gitignore','AGENTS.md','Directory.Build.props','Directory.Packages.props','Dockerfile','ENGINEERING_GUIDE.md','README.md','FinCore.slnx','compose.yaml','compose.delivery.yaml','global.json','requirements.md')
$selection = @($rootFiles | ForEach-Object { Get-Item -LiteralPath (Join-Path $root $_) })
$extensions = @{
    src=@('.cs','.csproj','.json')
    tests=@('.cs','.csproj','.json')
    tools=@('.cs','.csproj','.json')
    database=@('.sql','.sh','.bash')
    scripts=@('.ps1','.cjs')
    contracts=@('.yaml','.txt')
    docs=@('.md','.csv','.json','.txt','.trx')
}
foreach ($directory in $extensions.Keys) {
    $selection += @(Get-ChildItem -LiteralPath (Join-Path $root $directory) -Recurse -File | Where-Object {
        $_.Extension -in $extensions[$directory] -and
        $_.FullName -notmatch '[/\\](bin|obj|\.local|\.git|node_modules|TestResults|\.vs)[/\\]' -and
        $_.Name -notin @('export-manifest.json','archive-verification.json','reviewer-gate.json')
    })
}
$secrets = @()
foreach ($directory in @('.local/secrets','.local/delivery/secrets')) {
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $root $directory) -File -ErrorAction SilentlyContinue) {
        $value = [IO.File]::ReadAllText($file.FullName).Trim()
        if ($value.Length -ge 12) { $secrets += $value }
    }
}
$manifest = @()
$payloads = @{}
foreach ($file in $selection | Sort-Object FullName -Unique) {
    $relative = [IO.Path]::GetRelativePath($root,$file.FullName).Replace('\','/')
    if ([IO.Path]::IsPathRooted($relative) -or $relative -match '(^|/)\.\.(/|$)' -or $relative -match '(^|/)(\.local|\.git|bin|obj|node_modules|TestResults)(/|$)' -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe export path refused' }
    $parent = $file.Directory
    while ($parent.FullName -ne $root) {
        if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse-point export refused' }
        $parent = $parent.Parent
        if ($null -eq $parent) { throw 'Export path outside root' }
    }
    $text = [IO.File]::ReadAllText($file.FullName)
    foreach ($value in $secrets) { if ($text.Contains($value)) { throw "Known secret found in selected file: $relative" } }
    if ($text -match 'eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}' -or $text -match '-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----') { throw "Secret pattern in selected file: $relative" }
    $sourceHash = (Get-FileHash -LiteralPath $file.FullName).Hash
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    $normalized = $false
    if ($relative.StartsWith('docs/') -or $relative -eq 'AGENTS.md') {
        $safe = $text.Replace($root,'PROJECT_ROOT').Replace($root.Replace('\','\\'),'PROJECT_ROOT')
        $encodedRoot = [Text.Json.JsonSerializer]::Serialize($root,[type][string],[Text.Json.JsonSerializerOptions]::new()).Trim('"')
        $safe = $safe.Replace($encodedRoot,'PROJECT_ROOT').Replace([Environment]::UserName,'LOCAL_USER').Replace([Environment]::MachineName,'LOCAL_HOST')
        if ($safe -ne $text) { $normalized=$true; $bytes=[Text.Encoding]::UTF8.GetBytes($safe) }
    }
    $payloads[$relative] = $bytes
    $manifest += [pscustomobject]@{Path=$relative;Bytes=$bytes.Length;SourceSha256=$sourceHash;Sha256=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes));MetadataNormalized=$normalized}
}
$plan = [pscustomobject]@{DestinationFilename=[IO.Path]::GetFileName($destination);Files=$manifest.Count;UncompressedBytes=($manifest | Measure-Object Bytes -Sum).Sum;KnownSecretMatches=0;JwtPrivateKeyMatches=0;Selection='Explicit root files + directory/extension allowlist; forbidden dirs/reparse points excluded';Entries=$manifest}
[IO.File]::WriteAllText((Join-Path $evidence 'export-manifest.json'),($plan | ConvertTo-Json -Depth 8))
if ($PlanOnly) { Write-Output "DELIVERY_EXPORT_PLAN_PASS: $($manifest.Count) files; secret/path checks PASS; no ZIP created"; return }
foreach ($name in $(if($Edition -eq 'task012'){@('live-contract','current-database','test-verification')}else{@('runtime-summary','http-smoke','delivery-database','image-content-scan','test-verification','secret-acl')})) {
    $proof = Get-Content -LiteralPath (Join-Path $evidence "$name.json") -Raw | ConvertFrom-Json
    if (-not $proof.Passed) { throw 'Required delivery proof missing/nonpassing' }
}
$gate = Get-Content -LiteralPath (Join-Path $evidence 'reviewer-gate.json') -Raw | ConvertFrom-Json
if (-not $gate.Approved -or $gate.Reviewers.Count -ne 2) { throw 'Two independent reviewer approvals required before archive creation' }
foreach ($review in $gate.Reviewers) {
    if ((Get-FileHash -LiteralPath (Join-Path $root $review.Path)).Hash -ne $review.Sha256) { throw 'Approved reviewer report changed' }
}
if ((Test-Path -LiteralPath $destination) -or (Test-Path -LiteralPath ($destination+'.manifest.json'))) { throw 'Final ZIP/sidecar exists; refusing overwrite' }
Add-Type -AssemblyName System.IO.Compression
$stream = [IO.File]::Open($destination,[IO.FileMode]::CreateNew,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
try {
    $zip = [IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true)
    try {
        foreach ($entry in $manifest) {
            $source = Join-Path $root $entry.Path
            if ((Get-FileHash -LiteralPath $source).Hash -ne $entry.SourceSha256) { throw 'Selected source changed during export' }
            $item = $zip.CreateEntry($entry.Path,[IO.Compression.CompressionLevel]::Optimal)
            $content = $item.Open()
            try { $bytes=$payloads[$entry.Path]; $content.Write($bytes,0,$bytes.Length) }
            finally { $content.Dispose() }
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
$archive = [IO.Compression.ZipFile]::OpenRead($destination)
try {
    if ($archive.Entries.Count -ne $manifest.Count) { throw 'ZIP entry count mismatch' }
    foreach ($entry in $archive.Entries) {
        $expected = @($manifest | Where-Object Path -eq $entry.FullName)
        if ($expected.Count -ne 1 -or $entry.FullName.StartsWith('/') -or $entry.FullName -match '(^|/)\.\.(/|$)') { throw 'Unsafe/unexpected ZIP entry' }
        $content = $entry.Open()
        try { $sha=[Security.Cryptography.SHA256]::Create(); try { $hash=[Convert]::ToHexString($sha.ComputeHash($content)) } finally { $sha.Dispose() } }
        finally { $content.Dispose() }
        if ($hash -ne $expected[0].Sha256) { throw 'ZIP decompressed content hash mismatch' }
    }
} finally { $archive.Dispose() }
$result = [pscustomobject]@{Passed=$true;Filename=[IO.Path]::GetFileName($destination);Bytes=(Get-Item -LiteralPath $destination).Length;Files=$manifest.Count;Sha256=(Get-FileHash -LiteralPath $destination).Hash;Integrity='Every entry decompressed and SHA256 matched allowlist source; no unsafe/unexpected paths';KnownSecretMatches=0;Uploaded=$false}
$json = $result | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText((Join-Path $evidence 'archive-verification.json'),$json)
$sidecar = $result.PSObject.Copy()
$sidecar | Add-Member -NotePropertyName Entries -NotePropertyValue $manifest
[IO.File]::WriteAllText(($destination+'.manifest.json'),($sidecar | ConvertTo-Json -Depth 8))
Write-Output $json
