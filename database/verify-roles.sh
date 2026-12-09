#!/bin/bash
set -euo pipefail
for role in runtime migration; do
  export PGPASSWORD="$(cat /run/secrets/$role)"
  psql -X -h 127.0.0.1 -U "${POSTGRES_DB}_${role}" -d "$POSTGRES_DB" -At -v ON_ERROR_STOP=1 <<'SQL'
SELECT current_database(), current_user, marker FROM yui_environment.identity;
SELECT rolsuper, rolcreatedb, rolcreaterole, rolreplication, rolbypassrls,
       has_schema_privilege(current_user, 'yui', 'CREATE')
FROM pg_roles WHERE rolname=current_user;
SQL
done
unset PGPASSWORD
