#!/bin/bash
set -euo pipefail
# No xtrace or secret-bearing SQL/error output.
case "$POSTGRES_DB" in yui_dev|yui_test|yui_delivery) ;; *) echo "Invalid YUI database"; exit 1;; esac
if ! psql -X -q -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" >/dev/null 2>&1 <<'SQL'
\getenv db POSTGRES_DB
SELECT :'db' || '_migration' AS migration_role, :'db' || '_runtime' AS runtime_role \gset
CREATE ROLE :"migration_role" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION;
CREATE ROLE :"runtime_role" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION;
REVOKE ALL ON DATABASE :"db" FROM PUBLIC;
GRANT CONNECT ON DATABASE :"db" TO :"migration_role", :"runtime_role";
REVOKE CONNECT ON DATABASE postgres, template1 FROM PUBLIC;
REVOKE ALL ON SCHEMA public FROM PUBLIC;
CREATE SCHEMA yui AUTHORIZATION :"migration_role";
GRANT USAGE ON SCHEMA yui TO :"runtime_role";
CREATE SCHEMA yui_environment AUTHORIZATION yui_bootstrap;
CREATE TABLE yui_environment.identity (database_name text PRIMARY KEY, marker text NOT NULL);
INSERT INTO yui_environment.identity VALUES (current_database(), current_database() || '-foundation-v1');
REVOKE ALL ON SCHEMA yui_environment FROM PUBLIC;
REVOKE ALL ON yui_environment.identity FROM PUBLIC;
GRANT USAGE ON SCHEMA yui_environment TO :"runtime_role", :"migration_role";
GRANT SELECT ON yui_environment.identity TO :"runtime_role", :"migration_role";
SQL
then echo "YUI bootstrap failed (secret-bearing diagnostics suppressed)"; exit 1; fi
for kind in migration runtime; do
  if ! { cat "/run/secrets/$kind"; printf '\n'; } | bash /opt/yui/assign-password.bash "${POSTGRES_DB}_${kind}" >/dev/null 2>&1; then
    echo 'YUI password assignment failed (diagnostics suppressed)'; exit 1
  fi
done
