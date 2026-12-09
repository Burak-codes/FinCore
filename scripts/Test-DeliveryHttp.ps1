$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$folder = Join-Path $root 'docs/evidence/rebranding/delivery'
$null = New-Item -ItemType Directory -Path $folder -Force
$responses = [Collections.Generic.List[object]]::new()
$assertions = [Collections.Generic.List[object]]::new()
$client = [Net.Http.HttpClient]::new()
$client.BaseAddress = [Uri]'http://127.0.0.1:5081/'
$client.Timeout = [TimeSpan]::FromSeconds(20)
function Check([bool]$condition,[string]$name) {
    $assertions.Add([pscustomobject]@{Name=$name;Passed=$condition})
    if (-not $condition) { throw "Delivery assertion failed: $name" }
}
function CallApi {
    param([string]$Method,[string]$Route,$Body=$null,[string]$Token='',[string]$Key='',[int]$Expected=200)
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method),$Route)
    if ($Token) { $request.Headers.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer',$Token) }
    if ($Key) { $request.Headers.Add('Idempotency-Key',$Key) }
    if ($null -ne $Body) { $request.Content = [Net.Http.StringContent]::new(($Body | ConvertTo-Json -Depth 12 -Compress),[Text.Encoding]::UTF8,'application/json') }
    try {
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        $raw = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $data = if ($raw.TrimStart().StartsWith('{')) { $raw | ConvertFrom-Json } else { $raw }
        $safeBody = if ($Route -eq 'api/v1/auth/login' -and [int]$response.StatusCode -eq 200) {
            [pscustomobject]@{accessToken='[REMOVED]';expiresAt=$data.expiresAt}
        } else { $data }
        $responses.Add([pscustomobject]@{Utc=[DateTime]::UtcNow.ToString('o');Method=$Method;Route=$Route;Status=[int]$response.StatusCode;Body=$safeBody})
        Check ([int]$response.StatusCode -eq $Expected) "$Method $Route expected$Expected"
        if ($Expected -ge 400) { Check (-not ($raw -match 'StackTrace|Npgsql|Password=|SELECT |System\.Exception')) 'Public error excludes internal diagnostics' }
        return $data
    }
    finally { if ($response) { $response.Dispose() }; $request.Dispose() }
}
$passed = $false
try {
    $null = CallApi GET 'api/v1/health/live'
    $ready = CallApi GET 'api/v1/health/ready'
    Check ($ready.status -eq 'ready') 'Readiness dependency checks pass'
    $null = CallApi GET 'swagger/v1/swagger.json' -Expected 404
    $secret = Join-Path $root '.local/delivery/secrets'
    $login = [IO.File]::ReadAllText((Join-Path $secret 'delivery-admin-login')).Trim()
    $password = [IO.File]::ReadAllText((Join-Path $secret 'delivery-admin-password')).Trim()
    $admin = (CallApi POST 'api/v1/auth/login' @{username=$login;password=$password}).accessToken
    $initial = CallApi GET 'api/v1/reports/reconciliation' -Token $admin
    Check ($initial.totalAccounts -eq 0 -and $initial.matches -and $initial.totalActualBalance -eq 0) 'Fresh database has no accounts or prior financial data'
    $run = [Guid]::NewGuid().ToString('N')
    $customerPassword = 'Aa1!' + [Guid]::NewGuid().ToString('N')
    $nameA = 'delivery-a-' + $run
    $nameB = 'delivery-b-' + $run
    $a = CallApi POST 'api/v1/customers' @{username=$nameA;password=$customerPassword;firstName='Synthetic';lastName='DeliveryA'} -Token $admin -Expected 201
    $b = CallApi POST 'api/v1/customers' @{username=$nameB;password=$customerPassword;firstName='Synthetic';lastName='DeliveryB'} -Token $admin -Expected 201
    $aa = CallApi POST ("api/v1/customers/"+$a.id+"/accounts") @{} -Token $admin -Expected 201
    $bb = CallApi POST ("api/v1/customers/"+$b.id+"/accounts") @{} -Token $admin -Expected 201
    Check ($aa.balance -eq 0 -and $bb.balance -eq 0 -and $aa.currency -eq 'TRY' -and $bb.currency -eq 'TRY') 'Both accounts start at zero TRY'
    $tokenA = (CallApi POST 'api/v1/auth/login' @{username=$nameA;password=$customerPassword}).accessToken
    $tokenB = (CallApi POST 'api/v1/auth/login' @{username=$nameB;password=$customerPassword}).accessToken
    $deposit = CallApi POST 'api/v1/transactions/deposit' @{accountId=$aa.id;amount=1000;currency='TRY'} -Token $tokenA -Key ($run+'-deposit')
    $transferBody = @{sourceAccountId=$aa.id;targetAccountId=$bb.id;amount=300;currency='TRY'}
    $transfer = CallApi POST 'api/v1/transactions/transfer' $transferBody -Token $tokenA -Key ($run+'-transfer')
    $withdraw = CallApi POST 'api/v1/transactions/withdraw' @{accountId=$bb.id;amount=100;currency='TRY'} -Token $tokenB -Key ($run+'-withdraw')
    $replay = CallApi POST 'api/v1/transactions/transfer' $transferBody -Token $tokenA -Key ($run+'-transfer')
    Check ($replay.id -eq $transfer.id -and $replay.transactionNumber -eq $transfer.transactionNumber) 'Replay returns same terminal transaction'
    $failedBody = @{sourceAccountId=$aa.id;targetAccountId=$bb.id;amount=2000;currency='TRY'}
    $failed = CallApi POST 'api/v1/transactions/transfer' $failedBody -Token $tokenA -Key ($run+'-failed') -Expected 409
    Check ($failed.code -eq 'insufficient_funds') 'Valid insufficient-funds business rejection'
    $failedReplay = CallApi POST 'api/v1/transactions/transfer' $failedBody -Token $tokenA -Key ($run+'-failed') -Expected 409
    Check ($failedReplay.transactionId -eq $failed.transactionId) 'Failed replay has no second logical record'
    $balanceA = CallApi GET ("api/v1/accounts/"+$aa.id+"/balance") -Token $tokenA
    $balanceB = CallApi GET ("api/v1/accounts/"+$bb.id+"/balance") -Token $tokenB
    Check ($balanceA.balance -eq 700 -and $balanceB.balance -eq 200) 'Exact final balances A700 B200 after Success/Failed replays'
    $null = CallApi GET ("api/v1/accounts/"+$aa.id) -Token $tokenB -Expected 404
    $null = CallApi GET ("api/v1/accounts/"+$aa.id+"/transactions") -Token $tokenB -Expected 404
    $null = CallApi POST 'api/v1/transactions/deposit' @{accountId=$aa.id;amount=1;currency='TRY'} -Token $admin -Key ($run+'-admin') -Expected 403
    $null = CallApi GET ("api/v1/accounts/"+$aa.id) -Token ($tokenA+'tampered') -Expected 401
    $null = CallApi POST 'api/v1/transactions/deposit' @{accountId=$aa.id;amount=[decimal]1.001;currency='TRY'} -Token $tokenA -Key ($run+'-precision') -Expected 400
    $null = CallApi POST 'api/v1/transactions/deposit' @{accountId=$aa.id;amount='1,00';currency='TRY'} -Token $tokenA -Key ($run+'-comma') -Expected 400
    $historyA = CallApi GET ("api/v1/accounts/"+$aa.id+"/transactions") -Token $tokenA
    $historyB = CallApi GET ("api/v1/accounts/"+$bb.id+"/transactions") -Token $tokenB
    Check ($historyA.total -eq 3 -and $historyB.total -eq 2) 'Failed transfer visible only to source and Admin'
    $filtered = CallApi GET ("api/v1/accounts/"+$aa.id+"/transactions?type=Transfer&minAmount=300&maxAmount=300&sort=amount&direction=asc&page=1&pageSize=100") -Token $tokenA
    Check ($filtered.total -eq 1 -and $filtered.items[0].id -eq $transfer.id) 'History AND filters/paging/sort return exact transfer'
    $now = [DateTimeOffset]::UtcNow
    $start = [Uri]::EscapeDataString($now.AddMinutes(-5).ToString('o'))
    $end = [Uri]::EscapeDataString($now.AddMinutes(5).ToString('o'))
    $dated = CallApi GET ("api/v1/accounts/"+$aa.id+"/transactions?start="+$start+"&end="+$end) -Token $tokenA
    Check ($dated.total -eq 3) 'Explicit offset history range uses completed timestamps'
    $detail = CallApi GET ("api/v1/transactions/"+$transfer.id) -Token $tokenB
    Check ($detail.sourceAccountId -eq $null -and $detail.targetAccountId -eq $bb.id) 'Successful participant detail redacts foreign source'
    $null = CallApi GET ("api/v1/transactions/"+$failed.transactionId) -Token $tokenB -Expected 404
    $null = CallApi GET ("api/v1/transactions/"+$failed.transactionId) -Token $tokenA
    $day = $now.ToOffset([TimeSpan]::FromHours(3)).Date
    $dates = 'startDate='+$day.ToString('yyyy-MM-dd',[cultureinfo]::InvariantCulture)+'&endDate='+$day.AddDays(1).ToString('yyyy-MM-dd',[cultureinfo]::InvariantCulture)
    foreach ($kind in @('summary','transaction-statistics','daily','weekly','monthly')) {
        $report = CallApi GET ("api/v1/reports/"+$kind+'?'+$dates) -Token $admin
        Check ($report.timezone -eq 'Europe/Istanbul') "$kind reporting timezone"
        $totals = if ($kind -in @('summary','transaction-statistics')) { $report.totals } else {
            $sum = @{inflow=[decimal]0;outflow=[decimal]0;internalTransferVolume=[decimal]0;successCount=0;failedCount=0}
            foreach ($item in $report.items) { foreach ($property in @('inflow','outflow','internalTransferVolume','successCount','failedCount')) { $sum[$property] += $item.totals.$property } }
            [pscustomobject]$sum
        }
        Check ($totals.inflow -eq 1000 -and $totals.outflow -eq 100 -and $totals.internalTransferVolume -eq 300 -and $totals.successCount -eq 3 -and $totals.failedCount -eq 1) "$kind exact external/internal/status totals"
    }
    $accountB = CallApi GET ("api/v1/accounts/"+$bb.id+'/reports?'+$dates) -Token $tokenB
    Check ($accountB.totals.inflow -eq 300 -and $accountB.totals.outflow -eq 100 -and $accountB.totals.failedCount -eq 0) 'Target account report excludes failed transfer'
    $reconciliation = CallApi GET 'api/v1/reports/reconciliation' -Token $admin
    Check ($reconciliation.matches -and $reconciliation.mismatchedAccounts -eq 0 -and $reconciliation.totalActualBalance -eq 900 -and $reconciliation.totalExpectedBalance -eq 900 -and $reconciliation.difference -eq 0) 'Read-only whole-system reconciliation exact900 and zero mismatches'
    $passed = $true
}
finally {
    $client.Dispose()
    $report = [pscustomobject]@{Command='scripts/Test-DeliveryHttp.ps1';Host='Linux API at loopback5081';Passed=$passed;Assertions=$assertions;Responses=$responses;CredentialsAndTokens='Request credentials omitted; accessToken removed; no secrets retained'}
    $json = $report | ConvertTo-Json -Depth 20
    foreach ($credential in @($login,$password,$customerPassword,$tokenA,$tokenB,$admin)) {
        if ($credential -and $json.Contains($credential)) { throw 'Credential detected in smoke evidence; output refused' }
    }
    [IO.File]::WriteAllText((Join-Path $folder 'http-smoke.json'),$json)
}
Write-Output ("DELIVERY_HTTP_PASS: "+$assertions.Count+' assertions; '+$responses.Count+' actual HTTP responses; no credentials/tokens recorded')
