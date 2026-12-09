# FinCore — verified portfolio metrics

These statements refer to the recorded FinCore verification on **9 December 2026**, not a new test run during portfolio preparation.

| Ready-to-use metric | Evidence and qualification |
|---|---|
| **250/250 automated tests passed: 177 integration + 73 unit; 0 failed, 0 skipped.** | [Test verification](evidence/rebranding/test-verification.json); integration tests use real isolated PostgreSQL. |
| **45 MET / 6 UNVERIFIED across 51 acceptance criteria.** | [Current assessment](rebranding-acceptance.md); this is not 100% acceptance. |
| **4 application layers: API, Application, Domain, Infrastructure.** | [Architecture](architecture.md), [solution](../FinCore.slnx); a modular monolith. |
| **4 migration IDs preserved, identical generated SQL, no pending EF model changes after rebranding.** | [Model evidence](evidence/rebranding/model-after.json); offline comparison, not fresh migration execution. |
| **10 host API GET checks passed across Development/Production.** | [HTTP evidence](evidence/rebranding/http.json); health, Swagger visibility/schema, anonymous401. |
| **3 independent read-only reviews approved the scoped rebranding.** | [Security](reviews/rebranding-security.md), [financial](reviews/rebranding-financial.md), [regression](reviews/rebranding-regression.md); not security certification. |

## Short LinkedIn draft

> I built FinCore, an AI-assisted C# / ASP.NET Core backend portfolio project using PostgreSQL. It models synthetic TRY deposits, withdrawals, transfers, history, reporting, and reconciliation.
>
> My focus was financial correctness: exact monetary validation, atomic transactions, deterministic row locking, requester-scoped idempotency, and explicit failure handling. AI supported the engineering workflow, with human approvals, tests, and independent read-only reviews guiding the work.
>
> The latest recorded verification passed all 250 tests: 177 integration and 73 unit. The acceptance assessment is 45 MET / 6 UNVERIFIED. Clean installation, deployment replay, and performance remeasurement remain open. This is a local portfolio system, not a production payment service.

Add the repository URL only after you decide to publish. No employer endorsement, certification, AI-generated-code percentage, or production metric is inferred here.

## Claims to avoid

- LLM/RAG integration or an AI-powered application: AI assisted development, not runtime functionality.
- “Bank-grade,” “fully secure,” “production ready,” “exactly-once payments,” or real-money processing.
- 100% acceptance, a newly verified clean installation, or current DB-backed Docker deployment.
- Production throughput/latency SLAs or 100 simultaneous physical database connections.

The older 100,000-record benchmark remains [historical local evidence](performance.md). It was not rerun after rebranding and is excluded from the short current-metrics list.

Use the [architecture SVG](diagrams/fincore-architecture.svg), unauthenticated Swagger metadata, and a clearly labeled recorded-verification summary. Follow the [screenshot runbook](portfolio-screenshots.md); omit tokens, credentials, personal local paths, and raw logs.
