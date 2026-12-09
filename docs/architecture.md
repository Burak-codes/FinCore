# FinCore architecture

FinCore is one backend application arranged as a layered modular monolith.
The [diagram](diagrams/fincore-architecture.svg) distinguishes project references from runtime I/O.

| Project | References | Responsibility |
|---|---|---|
| FinCore.Api | Application, Infrastructure | HTTP contracts, policies, middleware and DI composition |
| FinCore.Application | Domain | Use-case interfaces and request/result/report contracts |
| FinCore.Infrastructure | Application, Domain | Identity, EF Core, financial engine and reporting adapters |
| FinCore.Domain | None of the application projects | Entities and exact financial/state rules |

The API composes concrete adapters for Application interfaces. PostgreSQL is a runtime
dependency of Infrastructure, not another source-code project. No additional service,
message broker, LLM or RAG component is required.

Financial writes use explicit Read Committed transactions and deterministic PostgreSQL
UUID row-lock ordering. Idempotency reservations, effects and outcomes share the same
transaction. Retry is bounded and only allowlisted server aborts qualify. Uncertain
commit outcomes are independently verified; absence alone does not prove rollback.

Reporting and reconciliation use read-only Repeatable Read snapshots. Store timestamps
in UTC, group reports by Europe/Istanbul, begin weeks on Monday and use exclusive end
boundaries. Failed outcomes are excluded from realized totals; system transfer volume
counts a logical transfer once.

Runtime and migration identities are separate. Physical yui schema/role/marker/resource
and JWT/config identifiers are intentional compatibility contracts; public branding
does not change those security boundaries. No automatic runtime migration is performed.

See [invariants](invariants.md), [API](api.md), [database operations](database.md),
[requirements](project-requirements.md) and [evidence status](status.md).
