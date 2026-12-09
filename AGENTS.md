# FinCore public repository guidance

FinCore is a synthetic TRY backend portfolio project. Product scope is defined in
docs/project-requirements.md, architecture in docs/architecture.md, workflow in
ENGINEERING_GUIDE.md, financial rules in docs/invariants.md, and current evidence
in docs/status.md and docs/acceptance-tests.md.

- API references Application/Infrastructure; Application references Domain;
  Infrastructure references Application/Domain. Domain has no application dependencies.
- Preserve exact money, ownership, transaction, idempotency, and immutable-history controls.
- Inspect and plan before changing code. Obtain explicit approval for sensitive operations.
- Never commit real credentials, local secrets, raw logs, private paths, or real customer data.
- Existing dev/test/delivery database/resource identities and JWT/config identifiers are
  compatibility contracts. Never bypass fixed-target/role/marker guards.
- Do not touch unrelated resources on5432/8080/6379. Confirm5080/5433/5434 availability.
- Docker Engine needs command-specific outside-sandbox human approval in a managed session.
  Pull, provisioning, migration and destructive cleanup require explicit operational scope.
- No automatic commit, push, publication, deployment, credential rotation or global settings.
- Financial/security changes and delivery require independent read-only review.
- Use process-only .local caches documented in README. Pin SDK10.0.404 and locked restore.
- Latest recorded suite:177integration+73unit=250PASS. Current acceptance:45MET/6UNVERIFIED.
  A documentation/snapshot operation is not a new test run. Zero executed tests is not success.
- Stop on secrets, wrong database identity, unauthorized effects or conflicting requirements.
  Report actual commands/results, counts, limitations, review findings and preserved resources.
