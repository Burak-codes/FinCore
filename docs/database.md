# FinCore database operations

| Environment | Fixed endpoint | Database / runtime role |
|---|---|---|
| dev | 127.0.0.1:5433 | yui_dev / yui_dev_runtime |
| test | 127.0.0.1:5434 | yui_test / yui_test_runtime |
| delivery | delivery-db:5432 on its Compose network | yui_delivery / yui_delivery_runtime |

The API checks database/user and the protected yui_environment.identity marker.
Test helpers reject targets other than the dedicated loopback test endpoint. Do not
generalize these guards, reuse unrelated services or substitute production credentials.

Host secret files live under ignored .local directories. Windows ACL provisioning
limits access to the current user, SYSTEM and Administrators; same-user/admin compromise
is outside that boundary. Compose file secrets are mounts, not a managed encrypted vault.

Runtime has restricted table/function privileges, not DDL or direct balance-update rights.
The migration role owns schema changes; bootstrap is separate. Financial SQL preserves
immutable terminal records, constraints and a constrained balance-leg function.

Existing migration IDs remain InitialManagement, FinancialEngine, FinancialFiniteBounds,
ReportingDateIndex with their timestamp prefixes in source. Generated before/after SQL
has the same recorded hash; this offline check is not a new migration execution.

For new environments, inspect names, ports and volume ownership; obtain explicit scope
for secret generation, pulls/provisioning, reviewed SQL/migration history and Admin
bootstrap. Read the scripts and pinned SQL hashes before execution. Never rerun initial
migrations against an existing history or use volume deletion as repair. The current
clean-install assessment remains UNVERIFIED. No one-command safe installer is claimed.

See README for host-only startup against an already prepared environment and
[delivery boundaries](delivery-plan.md). Do not execute archival wrapper/export scripts;
they deliberately fail before work. New test runs need new run IDs and add synthetic data.
