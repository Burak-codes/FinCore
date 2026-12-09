# FinCore — safe screenshot runbook

This runbook prepares screenshots. It does not authorize publication, new infrastructure, migrations, credential rotation, cleanup, or financial writes. Use a dedicated PowerShell7 session at the repository root; never paste secret values into the shell or Swagger.

## 1. Display existing test evidence without running tests

Use a neutral process-only prompt and crop to the output area. Inspect terminal/tab titles as well. The display must be labeled **recorded verification**, not a fresh test run.

```powershell
function prompt { 'FinCore> ' }
$proof = Get-Content ./docs/evidence/rebranding/test-verification.json -Raw | ConvertFrom-Json
$final = @($proof.Counts | Where-Object Phase -eq 'final')
if (-not $proof.Passed -or $final.Count -ne 2 -or
    ($final | Measure-Object Total -Sum).Sum -ne 250 -or
    ($final | Measure-Object Passed -Sum).Sum -ne 250 -or
    ($final | Measure-Object Failed -Sum).Sum -ne 0 -or
    ($final | Measure-Object Skipped -Sum).Sum -ne 0) {
    throw 'Recorded verification does not match the expected result.'
}
Clear-Host
Write-Host 'FinCore — RECORDED verification, 9 December 2026'
$final | Select-Object Kind, Total, Executed, Passed, Failed, Skipped | Format-Table -AutoSize
Write-Host 'Total: 250/250 passed; 0 failed; 0 skipped.'
Write-Host 'Acceptance: 45 MET / 6 UNVERIFIED.'
Write-Host 'Evidence display only — no tests were run by these commands.'
```

The immutable sanitized [integration](evidence/rebranding/final-integration.trx) and [unit](evidence/rebranding/final-unit.trx) records support the summary. Raw ignored TRX can expose host metadata; do not use it for a public screenshot.

## 2. Prepare an existing database-backed Swagger session

Swagger requires explicit environment configuration; the database-free health host does not expose it. This presentation uses the already initialized, isolated **test** environment. Do not run provisioning, bootstrap, or migrations for a screenshot.

In Docker Desktop, confirm the **existing** `yui-test-postgres` container is healthy and bound to `127.0.0.1:5434`. If stopped, ask the operator to start only that existing container. If missing, unhealthy, or unexpectedly configured, stop. Agent-issued Docker Engine commands require command-specific human approval.

Check file existence without displaying contents:

```powershell
foreach ($relative in @('.local/secrets/test-runtime', '.local/secrets/test-jwt-key')) {
    if (-not (Test-Path -LiteralPath $relative -PathType Leaf)) {
        throw 'Required local runtime configuration is missing; stop.'
    }
}
```

Apply the process-only cache settings, restore, and build in the [README](../README.md#installation-and-quick-start). Confirm SDK10.0.404 and a successful build. Avoid capturing raw build output with local paths.

Run the existing **read-only connectivity preflight**, which checks the fixed target/runtime role, foundation marker, and PostgreSQL18. This is one preflight test, not the full suite:

```powershell
dotnet test tests/FinCore.IntegrationTests/FinCore.IntegrationTests.csproj --no-build --no-restore --filter 'FullyQualifiedName~RuntimeConnectsToMarkedPostgres18_ThroughEfCore' --logger 'console;verbosity=minimal' -m:1 -nr:false
if ($LASTEXITCODE -ne 0) { throw 'Test database preflight failed; stop.' }
```

Expect exactly1 passed, 0 failed/skipped; zero executed is not success. Never bypass marker/target checks or substitute a connection string. Testhost access may require command-specific permission.

Check port availability, then start the current host API:

```powershell
if (@(Get-NetTCPConnection -State Listen -LocalPort 5080 -ErrorAction SilentlyContinue).Count) {
    throw 'Port 5080 is occupied; stop and inspect the owner.'
}
$env:Yui__Environment = 'test'
$env:Yui__Root = (Get-Location).Path
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet src/FinCore.Api/bin/Debug/net10.0/FinCore.Api.dll --urls http://127.0.0.1:5080
```

The `Yui__...` keys are intentional compatibility contracts. These commands expose no credential values. Startup and health read the fixed test target; unauthenticated Swagger viewing makes no financial changes.

## 3. Capture Swagger and architecture

Open `http://127.0.0.1:5080/swagger/index.html`:

- Confirm `/api/v1/health/ready` returns200. On503, stop; do not modify roles, markers, secrets, or schema.
- Confirm **FinCore — Financial Transaction System** as the title.
- Expand `AccountOperationRequest` or `TransferRequest` in Schemas; show required numeric `amount` and numeric example100.
- Stay unauthenticated. Do not open Authorize, submit login, or execute POST/PUT/PATCH requests.
- Do not assume port5081 or an old delivery container contains the current build. Production Swagger404 is expected; do not expose public Swagger for a screenshot.

For the diagram, open [the SVG](diagrams/fincore-architecture.svg) in a browser and use readable zoom. Crop to the asset. Exclude account avatars, unrelated tabs, personal paths, terminal titles, `.env`/`.local` contents, connection strings, and logs. If a credential/token appears, discard the image and investigate exposure rather than relying on blur.

Store local captures under Git-ignored `.local/portfolio/screenshots/`; review each image before sharing. This task creates documentation and an SVG, not live screenshots or public posts.

Stop the API with **Ctrl+C** and close the dedicated session. Do not kill unrelated processes or run Compose cleanup, `down -v`, prune, or database resets. Preserve existing containers and volumes.

## Optional: a genuinely new full test run

Only run this when a new run is wanted and authorized. The full suite adds synthetic data and includes controlled permission/rollback probes; it is not read-only. It requires the prepared test runtime/JWT/Admin files, fixed test DB, and a successful current build:

```powershell
$runId = 'portfolio-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')
pwsh ./scripts/Invoke-RebrandingVerification.ps1 -Stage Tests -RunId $runId
if ($LASTEXITCODE -ne 0) { throw 'New test run failed; do not publish a success claim.' }
```

New sanitized console evidence goes to `docs/evidence/rebranding/runs/<runId>/tests.json`; raw TRX goes to `TestResults/rebranding-<runId>/`. Preserve previous records. Check executed/pass/fail/skip counts and review the final screenshot yourself; redaction in a wrapper does not guarantee image privacy. Never claim a filtered single-test run as the full250 suite.
