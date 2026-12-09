# FinCore public acceptance assessment

Independently phrased project criteria; stable IDs and previously accepted states are retained.
**45 MET /0 UNMET /6 UNVERIFIED across51 criteria.** No new test, clean setup or benchmark run is implied.

TEST = recorded final177integration+73unit TRX; BUILD = recorded restore/build results;
MODEL = offline same-four-ID/SQL comparison; HTTP = recorded10GET checks;
SOURCE/REVIEW = unchanged implementation and retained scoped rebranding reviews.

| ID | Project criterion | Evidence / current limitation | State |
|---|---|---|---|
| REQ-A01 | Create a customer and Identity user atomically as Admin. | TEST: ManagementApiTests; ownership/lifecycle/atomicity. | MET |
| REQ-A02 | Allow Admin to update customer names without changing protected fields. | TEST: ManagementApiTests; ownership/lifecycle/atomicity. | MET |
| REQ-A03 | Return bounded deterministic customer lists to Admin. | TEST: ManagementApiTests; ownership/lifecycle/atomicity. | MET |
| REQ-A04 | Support multiple unique active zero-TRY accounts for a customer. | TEST: ManagementApiTests; ownership/lifecycle/atomicity. | MET |
| REQ-A05 | Scope account detail reads and reject unrelated customers. | TEST: ManagementApiTests; ownership/lifecycle/atomicity. | MET |
| REQ-A06 | Return the authorized current balance and verify reconciliation separately. | TEST: ManagementApiTests; ownership/lifecycle/atomicity. | MET |
| REQ-A07 | Restrict status management to Admin and serialize status/finance races. | TEST: ManagementApiTests + FinancialConcurrencyTests; status authorization and serialization. | MET |
| REQ-B01 | Apply an exact deposit to the target balance. | TEST: FinancialApi/Atomicity/Concurrency/RecordTests. | MET |
| REQ-B02 | Apply an exact withdrawal without permitting overdraft. | TEST: FinancialApi/Atomicity/Concurrency/RecordTests. | MET |
| REQ-B03 | Commit a transfer and its result as one conserved financial effect. | TEST: FinancialApi/Atomicity/Concurrency/RecordTests. | MET |
| REQ-B04 | Reject invalid money and insufficient funds without unintended effects. | TEST: FinancialApi/Atomicity/Concurrency/RecordTests. | MET |
| REQ-B05 | Generate unique transaction identifiers backed by database constraints. | TEST: FinancialApi/Atomicity/Concurrency/RecordTests. | MET |
| REQ-B06 | Use transient Pending and immutable terminal success/failure outcomes. | TEST: FinancialApi/Atomicity/Concurrency/RecordTests. | MET |
| REQ-C01 | Return only authorized account history. | TEST: HistoryApiTests; scope/filter/page/detail. | MET |
| REQ-C02 | Filter completion timestamps with inclusive start and exclusive end. | TEST: HistoryApiTests; scope/filter/page/detail. | MET |
| REQ-C03 | Restrict history to requested operation types. | TEST: HistoryApiTests; scope/filter/page/detail. | MET |
| REQ-C04 | Intersect inclusive monetary minimum/maximum filters correctly. | TEST: HistoryApiTests; scope/filter/page/detail. | MET |
| REQ-C05 | Apply default20 and maximum100 history page sizes. | TEST: HistoryApiTests; scope/filter/page/detail. | MET |
| REQ-C06 | Use allowlisted sort fields and deterministic unique tie-breaking. | TEST: HistoryApiTests; scope/filter/page/detail. | MET |
| REQ-C07 | Restrict transaction details to authorized participants or Admin. | TEST: HistoryApiTests; scope/filter/page/detail. | MET |
| REQ-D01 | Separate successful external flows and internal volume; omit Failed amounts. | TEST: ReportingApiTests/ReconciliationTests. | MET |
| REQ-D02 | Group daily results by Istanbul completion dates. | TEST: ReportingApiTests/ReconciliationTests. | MET |
| REQ-D03 | Group weeks using Istanbul dates and Monday boundaries. | TEST: ReportingApiTests/ReconciliationTests. | MET |
| REQ-D04 | Handle month/year boundaries correctly. | TEST: ReportingApiTests/ReconciliationTests. | MET |
| REQ-D05 | Report account transfer direction without expanding visibility. | TEST: ReportingApiTests/ReconciliationTests. | MET |
| REQ-D06 | Count logical statuses and internal transfers without duplication. | TEST: ReportingApiTests/ReconciliationTests. | MET |
| REQ-T01 | Build and start the ASP.NET Core10 backend with the pinned SDK. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T02 | Connect to the dedicated PostgreSQL18 environment with verified identity. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T03 | Expose versioned REST/DTO/status/OpenAPI contracts. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T04 | Enforce relational foreign-key, uniqueness and validity constraints. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T05 | Preserve atomicity, rollback and concurrency invariants. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T06 | Use exact decimal/numeric money and reject precision loss. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T07 | Protect terminal history and referenced records from deletion. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T08 | Reject malformed requests and invalid financial inputs. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T09 | Return controlled errors without sensitive diagnostics. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T10 | Keep project references acyclic and Domain independent. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T11 | Maintain narrow layer responsibilities assessed by independent review. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T12 | Provide meaningful Domain/Application unit tests. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T13 | Test API and transactions against actual isolated PostgreSQL. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T14 | Document HTTP, authorization and idempotency contracts. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-T15 | Remeasure the documented concurrent/high-volume local workload. | Not rerun for current public snapshot; image CLI/offline checks do not close this gate. | UNVERIFIED |
| REQ-E01 | Reproduce the complete backend from a clean environment. | Not rerun for current public snapshot; image CLI/offline checks do not close this gate. | UNVERIFIED |
| REQ-E02 | Verify the relational schema using actual PostgreSQL tests. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-E03 | Execute the four reviewed migrations on a fresh empty isolated database. | Not rerun for current public snapshot; image CLI/offline checks do not close this gate. | UNVERIFIED |
| REQ-E04 | Supply endpoint, request, response, error and authorization documentation. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-E05 | Deliver unit-test sources and recorded results. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-E06 | Deliver integration-test sources and recorded real-database results. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |
| REQ-E07 | Repeat a clean DB-backed Docker application build/run verification. | Not rerun for current public snapshot; image CLI/offline checks do not close this gate. | UNVERIFIED |
| REQ-E08 | Verify the complete isolated application/database Compose deployment. | Not rerun for current public snapshot; image CLI/offline checks do not close this gate. | UNVERIFIED |
| REQ-E09 | Replay installation instructions from a clean host/environment. | Not rerun for current public snapshot; image CLI/offline checks do not close this gate. | UNVERIFIED |
| REQ-E10 | Describe the implemented architecture and technical rationale. | TEST/BUILD/MODEL/HTTP and scoped SOURCE/REVIEW, as applicable. | MET |

Recorded evidence: [test verification](evidence/rebranding/test-verification.json),
[model](evidence/rebranding/model-after.json), [HTTP](evidence/rebranding/http.json).
MET refers to documented local scope, not production certification. DBR-01/02,
real network partition, production capacity and full CI enforcement remain open.
