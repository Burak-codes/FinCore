#!/bin/bash
set -euo pipefail
# Fixed identifiers only; never accept a SQL fragment or credential in argv.
role="$1"
case "$role" in yui_dev_migration|yui_dev_runtime|yui_test_migration|yui_test_runtime|yui_delivery_migration|yui_delivery_runtime|yui_bootstrap|yui_missing_canary) ;; *) exit 2;; esac
IFS= read -r password
password="${password%$'\r'}"
[ -n "$password" ] || exit 2
# psql/libpq performs supported client-side SCRAM encryption. Session-only logging
# restrictions also keep the verifier out of statement/error logs. Global logging stays on.
export PGOPTIONS='-c password_encryption=scram-sha-256 -c log_statement=none -c log_min_error_statement=panic'
printf '%s\n%s\n' "$password" "$password" | psql -X -q -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -c "\password $role"
unset password
