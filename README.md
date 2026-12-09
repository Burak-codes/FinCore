# FinCore — Financial Transaction System

An AI-assisted backend engineering portfolio project focused on financial correctness, explicit security boundaries, and evidence-based verification.

**Latest recorded result: 250/250 tests passed — 177 integration + 73 unit.**

**Current acceptance assessment: 45 MET / 6 UNVERIFIED.**

## Project Overview

FinCore models customer accounts, deposits, withdrawals, transfers, history, reporting, and reconciliation using **synthetic TRY balances**. It is a C# / ASP.NET Core layered modular monolith with no connection to a bank or payment network.

AI tools assisted the engineering workflow. The application itself has no LLM, RAG, or other AI-powered product features.

## Key Features

- Customer and account management with separate Admin and Customer permissions.
- Zero-opening TRY accounts, exact monetary validation, and active/inactive account controls.
- Atomic deposits, withdrawals, and transfers with requester-scoped idempotency.
- Authorized transaction history with filtering, deterministic sorting, and bounded pagination.
- Daily, weekly, and monthly reports based on the Europe/Istanbul calendar.
- Read-only account and system reconciliation against successful financial movements.
- OpenAPI/Swagger, structured ProblemDetails, correlation IDs, and health endpoints.

## Technology Stack

| Area | Implementation |
|---|---|
| Language and web framework | C# / ASP.NET Core 10 |
| Host toolchain | .NET SDK 10.0.404, central package versions, package lock files |
| Persistence | PostgreSQL 18, EF Core 10, Npgsql |
| Authentication | ASP.NET Core Identity and JWT bearer validation |
| API documentation | OpenAPI / Swagger UI through Swashbuckle |
| Testing | xUnit, WebApplicationFactory, real isolated PostgreSQL integration tests |
| Packaging | Digest-pinned multi-stage Dockerfile and separate Compose configurations |

Node.js is optional local validation tooling, not an application runtime dependency. The application does not require Redis, Kafka, or a separate identity service.

## System Architecture

![FinCore architecture: project references and runtime interactions](docs/diagrams/fincore-architecture.svg)

| Project | Responsibility | References |
|---|---|---|
| `FinCore.Api` | HTTP controllers, DTOs, middleware, policies, DI composition root | Application, Infrastructure |
| `FinCore.Application` | Use-case interfaces and request/report contracts | Domain |
| `FinCore.Domain` | Entities, monetary rules, financial state rules | No other application project |
| `FinCore.Infrastructure` | Identity, EF Core, PostgreSQL financial engine and reporting adapters | Application, Domain |

The API composes Infrastructure adapters for Application interfaces. PostgreSQL I/O is a runtime interaction, not another project layer. Dependency injection does not introduce an Application-to-Infrastructure reference.

The solution includes four application projects and two test projects. The separate `tools/FinCore.Performance` project is built independently. See the [architecture decisions](docs/architecture.md) and [compatibility map](docs/rebranding.md).

## Financial Integrity and Security

- **Exact money:** C# `decimal` and PostgreSQL `numeric(18,2)`; positive TRY amounts with at most two decimals. Invalid precision and overflow are rejected rather than rounded.
- **Atomic effects:** balance changes, idempotency reservation, and terminal results share a transaction. Failures confirmed to abort roll back their effects; uncertain commit outcomes are verified separately.
- **Concurrency:** account row locks follow a deterministic PostgreSQL UUID order. Bounded retries apply only to allowlisted server-abort conditions. Uncertain commits require authoritative verification and, when unresolved, the same idempotency key.
- **Recorded outcomes:** valid business rejections can persist as Failed without balance effects. Terminal records have application and database protections against direct modification/deletion.
- **Authorization:** JWT signature, issuer, audience, lifetime, subject, and current database roles are checked. Customers are scoped to authorized accounts; Admin and dual-role principals cannot initiate financial operations.
- **Database boundaries:** separate runtime/migration identities, fixed target/role/marker checks, restricted grants, and no automatic runtime migrations.
- **Read consistency:** reporting and reconciliation use read-only Repeatable Read snapshots. Failed operations do not contribute to realized monetary totals; system reports count each internal transfer once.

These controls apply within the documented local threat model. Application-level ownership checks are not a guarantee against a compromised runtime identity or database administrator. See [financial invariants](docs/invariants.md) and the [security review](docs/reviews/rebranding-security.md).

## AI-Assisted Engineering Approach

AI supported repository inspection, scoped implementation, test/failure-scenario analysis, documentation, and independent read-only reviews. The workflow is **inspect → baseline → plan → human approval → implement → validate → review → report**.

Human approval controls scope, architecture, sensitive operations, and publication. Financial invariants, the acceptance matrix, actual test artifacts, and independent review findings provide checks on AI-generated work. Tests or AI reviews alone are not proof of complete safety.

The [engineering guide](ENGINEERING_GUIDE.md) records the workflow. AI assistance describes how FinCore was engineered; it is not a runtime feature or a claim of autonomous development.

## Testing and Verification

The latest recorded FinCore test run is dated **9 December 2026**. Portfolio documentation preparation does not represent another test run.

| Recorded check | Result | Evidence |
|---|---|---|
| Unit tests | 73 passed | [Unit TRX](docs/evidence/rebranding/final-unit.trx) |
| Integration tests | 177 passed | [Integration TRX](docs/evidence/rebranding/final-integration.trx) |
| Full suite | **250 passed, 0 failed, 0 skipped** | [Counts, hashes, baseline comparison](docs/evidence/rebranding/test-verification.json) |
| Locked restore; Debug/Release builds | Passed; builds report 0 warnings/errors | [Restore](docs/evidence/rebranding/restore.json), [Debug](docs/evidence/rebranding/build.json), [Release](docs/evidence/rebranding/release.json) |
| Offline EF comparison | Same 4 migration IDs and generated SQL hash; no pending model changes | [Before](docs/evidence/rebranding/model-before.json), [after](docs/evidence/rebranding/model-after.json) |
| Host API | 10 GET checks passed across Development/Production | [HTTP evidence](docs/evidence/rebranding/http.json) |
| Docker build / Linux CLI | Passed; not a DB-backed deployment | [Build](docs/evidence/rebranding/docker-build.json), [runtime](docs/evidence/rebranding/docker-runtime.json) |
| Acceptance | **45 MET / 6 UNVERIFIED** | [Current 51-row assessment](docs/acceptance-tests.md) |

Tests cover monetary boundaries, rollback, idempotency, genuine database concurrency, stale roles, ownership, immutable history, calendar boundaries, and reconciliation. Integration tests use a fixed isolated PostgreSQL target, not an in-memory replacement. The 250 baseline case identities were preserved through rebranding.

Independent [financial](docs/reviews/rebranding-financial.md), [security](docs/reviews/rebranding-security.md), and [regression](docs/reviews/rebranding-regression.md) reviews approved the scoped rebranding. Historical task evidence remains historical.

## Installation and Quick Start

### Prerequisites

Use .NET SDK **10.0.404**, PowerShell 7, and NuGet access for the documented host workflow. Full API functionality requires initialized, isolated PostgreSQL 18 databases and locally provisioned secret files. Windows ACL-based provisioning is the verified host setup; the packaged application has Linux execution evidence.

Run commands from the repository root. No real credentials belong in `.env.example`, command arguments, logs, or Git. The application does **not** automatically load `.env`.

### Build and run the database-free health host

Use a dedicated terminal. These cache settings affect only that process:

~~~powershell
$env:DOTNET_CLI_HOME = Join-Path (Get-Location) '.local/dotnet'
$env:NUGET_PACKAGES = Join-Path (Get-Location) '.local/nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'

dotnet --version  # Expected: 10.0.404
dotnet restore FinCore.slnx --locked-mode --source https://api.nuget.org/v3/index.json --disable-parallel -m:1 -nr:false
if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
dotnet build FinCore.slnx --no-restore -m:1 -nr:false -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

Remove-Item Env:Yui__Environment, Env:Yui__Root, Env:Yui__PoolMaximum -ErrorAction SilentlyContinue
if (@(Get-NetTCPConnection -State Listen -LocalPort 5080 -ErrorAction SilentlyContinue).Count) {
    throw 'Port 5080 is occupied; stop and inspect the owner.'
}
dotnet src/FinCore.Api/bin/Debug/net10.0/FinCore.Api.dll --urls http://127.0.0.1:5080
~~~

Open `http://127.0.0.1:5080/api/v1/health/live`. Without explicit `Yui:Environment`, this mode provides database-free liveness only; it does not expose business endpoints, readiness, or Swagger. Stop with **Ctrl+C**.

### Run the full API against an already initialized environment

The `dev` target is `127.0.0.1:5433` / `yui_dev`; `test` is `127.0.0.1:5434` / `yui_test`. Do not substitute another database or a production connection string. Apply the cache settings above, confirm the intended environment is healthy, and ensure port 5080 is free:

~~~powershell
# Requires the existing dev runtime/JWT secret files and expected database marker.
$env:Yui__Environment = 'dev'
$env:Yui__Root = (Get-Location).Path
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet src/FinCore.Api/bin/Debug/net10.0/FinCore.Api.dll --urls http://127.0.0.1:5080
~~~

The [screenshot runbook](docs/portfolio-screenshots.md) uses the existing test environment for a read-only Swagger presentation. Business operations require authentication; Swagger metadata can be inspected without logging in.

### Provisioning a new environment

A fresh checkout includes neither databases nor credentials. Provisioning is a separate operator workflow: inspect names/ports/volumes, create protected local secrets, provision an isolated database, apply the four reviewed migrations with the migration identity, and explicitly bootstrap the initial Admin. Do not use initial migrations or bootstrap as a blind repair for an existing environment.

Review [database procedures](docs/database.md), the [delivery resource plan](docs/delivery-plan.md), `compose.yaml`, and `compose.delivery.yaml` before execution. New resources, image pulls, migrations, and cleanup require explicit operational approval in the managed workflow. Do not run destructive cleanup or alter unrelated resources on ports 5432/8080/6379. A new clean FinCore installation is **UNVERIFIED** in the current assessment.

Legacy `yui_*` identities, `Yui__...` configuration keys, JWT identifiers, secret paths, and `YUI` account numbers are intentional compatibility contracts. Do not rename them to match the public brand. Historical code paths map to `FinCore.*` equivalents. Archived TASK verification/export wrappers deliberately stop before execution to protect old evidence.

### Run the suite when the isolated test environment is ready

~~~powershell
$runId = 'portfolio-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ')
pwsh ./scripts/Invoke-RebrandingVerification.ps1 -Stage Tests -RunId $runId
if ($LASTEXITCODE -ne 0) { throw 'Tests failed; inspect the new evidence.' }
~~~

Build first. The suite requires the prepared test runtime/JWT/Admin secret files and fixed test database. It **adds synthetic records** and includes controlled rollback/permission tests; it is not read-only. Testhost/DB access may require command-specific permission. Expect 177 integration and 73 unit cases, no failures or skipped tests; zero executed tests is not success. Each new run uses a unique evidence directory.

## API Documentation

For a configured **Development** host on loopback port 5080:

- Swagger UI: `http://127.0.0.1:5080/swagger/index.html`
- OpenAPI JSON: `http://127.0.0.1:5080/swagger/v1/swagger.json`
- Liveness: `http://127.0.0.1:5080/api/v1/health/live`
- Readiness: `http://127.0.0.1:5080/api/v1/health/ready`

Swagger is disabled in Production. The separate delivery configuration uses loopback port 5081; do not assume an old delivery container runs the current build.

| Area | Representative routes |
|---|---|
| Authentication | `POST /api/v1/auth/login` |
| Management | `/api/v1/customers`, `/api/v1/accounts` |
| Financial commands | `POST /api/v1/transactions/deposit`, `POST /api/v1/transactions/withdraw`, `POST /api/v1/transactions/transfer` |
| History | `GET /api/v1/accounts/{accountId}/transactions` |
| Reporting | `/api/v1/reports/summary`, `/daily`, `/weekly`, `/monthly` |
| Reconciliation | `GET /api/v1/reports/reconciliation` |

Financial POSTs require `Idempotency-Key`. Amounts are required JSON numbers; Swagger documents `number`/`decimal` with numeric example `100`. See the [API contract](docs/api.md) for DTOs, authorization, HTTP responses, and errors.

## Known Limitations

- This is a synthetic local portfolio system. No production-readiness or complete-security claim is made.
- **Six criteria remain UNVERIFIED:** performance remeasurement (REQ-T15), clean backend setup (REQ-E01), fresh migration execution (REQ-E03), clean DB-backed Docker run (REQ-E07), Compose deployment (REQ-E08), and clean README installation replay (REQ-E09).
- The historical 100,000-record benchmark was not rerun after rebranding. Concurrent HTTP correctness tests do not establish production capacity or 100 simultaneous physical database sessions.
- Current Docker evidence proves image build and an isolated Linux CLI run. DB-backed Docker HTTP and actual healthcheck execution were not repeated.
- Real network partition/COMMIT packet-loss behavior, full CI enforcement, and production capacity remain unverified. Credential-rotation debts DBR-01/DBR-02 remain deferred.
- File-backed secrets use host ACLs, not a managed encrypted vault. Host provisioning is not claimed to be platform-independent.

For sharing, see [verified LinkedIn metrics](docs/portfolio-notes.md) and [safe screenshot instructions](docs/portfolio-screenshots.md). Selected dated verification evidence is retained without modification. Public requirements are independently written in [project requirements](docs/project-requirements.md). Private development records are excluded from this separate publication history.
