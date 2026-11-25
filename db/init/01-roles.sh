#!/bin/sh
# Bootstraps the SnapFix database and its two roles. Runs once, on first start of an empty
# PostgreSQL container (docker-entrypoint-initdb.d). The Testcontainers fixture uses the same file.
#
#   snapfix_migrator  owns the schema and runs migrations. Never used by the running app.
#   snapfix_app       the runtime role: DML only, not an owner, no BYPASSRLS, so row-level
#                     security always applies to it.
#
# In Azure (M7) the same statements run as a one-off bootstrap against the managed server.
# No "set -u": the postgres entrypoint *sources* non-executable scripts, and -u would leak into it.
set -e

: "${SNAPFIX_DB:?}" "${SNAPFIX_MIGRATOR_PASSWORD:?}" "${SNAPFIX_APP_PASSWORD:?}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres \
  -v db="$SNAPFIX_DB" \
  -v migrator_password="$SNAPFIX_MIGRATOR_PASSWORD" \
  -v app_password="$SNAPFIX_APP_PASSWORD" <<'EOSQL'
CREATE ROLE snapfix_migrator LOGIN PASSWORD :'migrator_password';
CREATE ROLE snapfix_app LOGIN PASSWORD :'app_password'
  NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS;

CREATE DATABASE :"db" OWNER snapfix_migrator;
REVOKE ALL ON DATABASE :"db" FROM PUBLIC;
GRANT CONNECT ON DATABASE :"db" TO snapfix_app;

\connect :"db"

ALTER SCHEMA public OWNER TO snapfix_migrator;
REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO snapfix_app;

-- Every table/sequence the migrator creates is automatically usable (DML only) by the app.
ALTER DEFAULT PRIVILEGES FOR ROLE snapfix_migrator IN SCHEMA public
  GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO snapfix_app;
ALTER DEFAULT PRIVILEGES FOR ROLE snapfix_migrator IN SCHEMA public
  GRANT USAGE, SELECT ON SEQUENCES TO snapfix_app;
EOSQL
