# FinCore engineering workflow

This is independently written guidance for the public portfolio project. It describes
an AI-assisted engineering process, not an LLM/RAG feature or autonomous operation.

1. Inspect the repository, authority documents, current state and operational boundaries.
2. Establish an actual baseline; preserve original output and distinguish recorded evidence.
3. Plan a bounded change and obtain human approval for scope and sensitive actions.
4. Implement the smallest change while preserving financial invariants and layer boundaries.
5. Validate with meaningful unit, real PostgreSQL integration and contract checks as applicable.
6. Obtain independent read-only financial/security/regression review; resolve blocking findings.
7. Report changes, executed checks, counts, uncertainty and protected resources honestly.

AI tools may assist analysis, implementation, failure-scenario design and documentation.
Human decisions and observed evidence remain authoritative. Tests and AI review alone
are not a production-readiness or complete-security guarantee.

Never expose credentials or use real financial/customer data. Keep caches and raw outputs
in ignored local directories. Runtime, migration and bootstrap responsibilities are separate.
No migration runs automatically at API startup. Publication and destructive operations
require explicit human approval. Preserve historical test records; new runs use new IDs.

The public requirements are docs/project-requirements.md; the51-row evidence assessment is
docs/acceptance-tests.md. The reference contract is not complete automated CI enforcement.
