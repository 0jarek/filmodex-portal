#!/bin/sh
# Tworzy role i obie bazy oraz ustawia hasła ról. Działa jako administrator PostgreSQL.
# Można uruchamiać wielokrotnie: przy zmianie pliku z hasłem ustawia nowe hasło.
# Połączenie: PGHOST, PGUSER. Hasła: pliki db_* w katalogu SECRETS_DIR.
set -eu
SECRETS_DIR="${SECRETS_DIR:-/run/secrets}"
MAIN_DB="${MAIN_DB:-filmodex}"
SECRETS_DB="${SECRETS_DB:-filmodex_secrets}"
if [ -f "$SECRETS_DIR/db_superuser" ]; then
    PGPASSWORD="$(cat "$SECRETS_DIR/db_superuser")"
    export PGPASSWORD
fi

sql() { psql -X -q -v ON_ERROR_STOP=1 -d "${DB:-postgres}" "$@"; }

for role in migrator identity catalog availability user_data search secrets_api secrets_worker backup; do
    file="$SECRETS_DIR/db_$role"
    [ -s "$file" ] || { echo "Brak hasła: $file" >&2; exit 1; }
    # psql sam czyta plik, więc hasło nie pojawia się w argumentach procesu.
    PWFILE="$file" sql -v role="filmodex_$role" <<'SQL'
\set password `cat "$PWFILE"`
SELECT format('CREATE ROLE %I', :'role') WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'role') \gexec
ALTER ROLE :"role" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD :'password';
SQL
done

sql -c "ALTER ROLE filmodex_search SET default_transaction_read_only = on"
# Proces kopii musi przeczytać wszystko, ale zmienić może tylko swoje tabele (nadaje je migracja).
sql -c "GRANT pg_read_all_data TO filmodex_backup WITH INHERIT TRUE, SET FALSE"
sql -c "REVOKE ALL ON DATABASE postgres FROM PUBLIC" -c "REVOKE ALL ON DATABASE template1 FROM PUBLIC"

database() {
    name="$1"; shift
    sql -v name="$name" <<'SQL'
SELECT format('CREATE DATABASE %I OWNER filmodex_migrator', :'name')
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = :'name') \gexec
REVOKE ALL ON DATABASE :"name" FROM PUBLIC;
SQL
    for role in "$@"; do
        sql -v name="$name" -v role="filmodex_$role" <<'SQL'
GRANT CONNECT ON DATABASE :"name" TO :"role";
SQL
    done
    DB="$name" sql -c "REVOKE ALL ON SCHEMA public FROM PUBLIC"
}

database "$MAIN_DB" identity catalog availability user_data search backup
database "$SECRETS_DB" secrets_api secrets_worker backup

# Na którym dysku leży baza. Proces kopii ostrzega, gdy kopie trafiają na ten sam. Sam nie ma dostępu do plików bazy.
sql -v name="$MAIN_DB" <<'SQL'
SELECT coalesce((SELECT (regexp_split_to_array(line, ' '))[3]
    FROM regexp_split_to_table(pg_read_file('/proc/self/mountinfo'), E'\n') line
    WHERE current_setting('data_directory') LIKE (regexp_split_to_array(line, ' '))[5] || '/%'
    ORDER BY length((regexp_split_to_array(line, ' '))[5]) DESC LIMIT 1), '') AS disk \gset
ALTER DATABASE :"name" SET filmodex.disk = :'disk';
SQL
echo "Role i bazy są gotowe."
