# FinCore delivery boundaries

compose.yaml defines separate dev/test databases. compose.delivery.yaml defines a
separate app/database network with runtime secrets only mounted into the API. Database
administrator/migration credentials are not API mounts. Existing resource names and
ports are compatibility contracts; never recreate an occupied target automatically.

Fresh setup is a separately approved sequence: check isolation; create ACL-protected
local secrets; build/provision the intended resources; apply the exact reviewed four
migrations with a migration identity; explicitly bootstrap the initial Admin; start the
API; then verify actual health/HTTP/schema/grants. Check every exit and stop on mismatch.
Inspect current script parameters before any operation. Do not treat this description
as permission or as evidence that the full sequence was replayed for this public tree.

Dockerfile pins SDK/runtime digests. Intended runtime settings are nonroot1654:1654,
read-only filesystem, tmpfs, capability drop and no-new-privileges. Recorded FinCore
verification covers image build and isolated Linux CLI execution, not a new DB-backed
Docker HTTP/healthcheck or clean Compose deployment. Those gates remain UNVERIFIED.

Pull/provision/migration/cleanup require explicit operational approval. No global prune,
down -v, DB drop/truncate, secret rotation or existing-resource reset is a quick-start
step. Archived capture/export scripts are frozen to protect old evidence.
