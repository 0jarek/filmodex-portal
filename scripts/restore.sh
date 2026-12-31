#!/bin/sh
# Odtwarza obie bazy i obrazki z folderu utworzonego przez backup.sh albo przez panel. Obecne dane portalu zostaną zastąpione.
# Użycie: scripts/restore.sh backup/filmodex-RRRRMMDD-GGMMSS [--tak] [--bez-kopii]
#   --tak        nie pyta o zgodę
#   --bez-kopii  nie zapisuje wcześniej kopii obecnych danych (gdy obecna baza jest uszkodzona)
set -eu
umask 077
start="$PWD"
copy="" yes=0 save=1
for argument in "$@"; do
    case "$argument" in
        --tak) yes=1 ;;
        --bez-kopii) save=0 ;;
        -*) echo "Nieznana opcja: $argument" >&2; exit 2 ;;
        /*) copy="$argument" ;;
        *) copy="$start/$argument" ;;
    esac
done
cd "$(dirname "$0")/.."
. scripts/common.sh

[ -n "$copy" ] || fail "podaj folder kopii, np. scripts/restore.sh backup/filmodex-20261226-030000"
[ -f "$copy/SHA256SUMS" ] || fail "to nie jest folder kopii: $copy"
(cd "$copy" && sha256sum --check --quiet SHA256SUMS) || fail "pliki kopii są uszkodzone"
current="$(key_marks)"
[ -s "$copy/klucze.sha256" ] || fail "w kopii brakuje listy kluczy"
while read -r mark; do
    echo "$current" | grep -q "$mark" || fail "folder secrets ma inne klucze niż ta kopia. Przywróć pliki api_encryption_keys i worker_encryption_key"
done <"$copy/klucze.sha256"

if [ "$yes" = 0 ]; then
    printf 'Dane portalu zostaną zastąpione kopią %s. Wpisz TAK, aby kontynuować: ' "$(basename "$copy")"
    read -r answer
    [ "$answer" = TAK ] || fail "przerwano, nic się nie zmieniło"
fi

sql() { docker compose exec -T db psql -X -q -U postgres -v ON_ERROR_STOP=1 "$@"; }
# Odpowiedź bazy. Nieudane pytanie przerywa pracę, a nigdy nie znaczy „nie ma”. Dlatego sql nie może stać wprost w [ ] ani w pętli for.
ask() { sql -At -d "$1" -c "$2" || fail "baza $1 nie odpowiedziała na pytanie kontrolne"; }
drop_new() { sql -c "DROP DATABASE IF EXISTS odtwarzana WITH (FORCE)" -c "DROP DATABASE IF EXISTS odtwarzana_secrets WITH (FORCE)"; }

docker compose up -d --wait db >/dev/null 2>&1 || fail "baza danych nie działa"
docker compose run --rm db-init >/dev/null 2>&1 || fail "nie udało się przygotować ról bazy"
services="$(docker compose ps --services --status running)" || fail "nie udało się sprawdzić, co jest uruchomione"
running="$(echo "$services" | grep -E '^(web|api|worker|backup)$' | tr '\n' ' ')" || true

swapped=0
finish() {
    code=$?
    trap - EXIT
    if [ "$swapped" = 0 ]; then
        drop_new >/dev/null 2>&1 || true
        # shellcheck disable=SC2086
        [ -z "$running" ] || docker compose start $running >/dev/null 2>&1 || true
        echo "Odtworzenie się nie udało. Dotychczasowe dane zostały bez zmian." >&2
    fi
    exit "$code"
}
trap finish EXIT
trap 'exit 1' INT TERM

# shellcheck disable=SC2086
[ -z "$running" ] || docker compose stop $running >/dev/null 2>&1
if [ "$save" = 1 ]; then
    filled="$(ask filmodex "SELECT to_regclass('identity.users') IS NOT NULL")"
    # Tylko wyraźne „f” znaczy, że to nowa instalacja i nie ma czego zapisywać.
    case "$filled" in
        t) ;;
        f) save=0 ;;
        *) fail "nie wiadomo, czy w portalu są już dane. Jeśli baza jest uszkodzona, dodaj --bez-kopii" ;;
    esac
fi
if [ "$save" = 1 ]; then
    echo "Zapisuję kopię obecnych danych."
    # Wysoki limit, żeby rotacja nie usunęła kopii, którą właśnie odtwarzamy.
    FILMODEX_BACKUP_KEEP=100000 sh scripts/backup.sh || fail "nie udało się zapisać obecnych danych. Jeśli są uszkodzone, dodaj --bez-kopii"
fi

echo "Odtwarzam bazy."
drop_new >/dev/null 2>&1
docker compose run --rm -e MAIN_DB=odtwarzana -e SECRETS_DB=odtwarzana_secrets db-init >/dev/null 2>&1 || fail "nie udało się utworzyć baz"
restore() { docker compose exec -T db pg_restore -U postgres --exit-on-error --single-transaction -d "$2" <"$copy/$1.dump"; }
restore filmodex odtwarzana
restore filmodex_secrets odtwarzana_secrets

# Kopia z nowszej wersji portalu nie pasuje do starszego programu.
for pair in odtwarzana:Main odtwarzana_secrets:Secrets; do
    scripts="$(ask "${pair%%:*}" "SELECT coalesce(substring(scriptname from '[0-9]{4}_[^.]*[.]sql'), 'nieznany') FROM migrations.applied")"
    [ -n "$scripts" ] || fail "w kopii nie ma listy migracji"
    for script in $scripts; do
        [ -f "src/Filmodex.Migrations/Scripts/${pair##*:}/$script" ] || fail "kopia pochodzi z nowszej wersji portalu niż ta w folderze"
    done
done

# Sesje i linki do haseł mogły zostać unieważnione już po zrobieniu kopii, więc nie wracają.
# Rewizja wyższa niż licznik pluginu każe mu od razu porównać listy, a starszej wersji wysłać wszystko od nowa. Bez tego zmiany nowsze niż kopia by przepadły.
sql -d odtwarzana <<'SQL'
BEGIN;
DELETE FROM identity.sessions;
DELETE FROM identity.flows;
DELETE FROM identity.links WHERE kind IN ('reset', 'email_change') AND used_at IS NULL;
DELETE FROM availability.refresh_requests;
-- Prośba o kopię sprzed odtworzenia jest już nieaktualna. Starsze kopie nie mają tej tabeli.
SELECT 'DELETE FROM backup.runs WHERE status IN (''queued'', ''running'')' WHERE to_regclass('backup.runs') IS NOT NULL \gexec
-- Newsletter z kopii mógł już wyjść, więc sam nie rusza. Decyduje administrator.
SELECT 'UPDATE user_data.newsletters SET scheduled_at = NULL, state = CASE state WHEN ''sending'' THEN ''paused'' ELSE ''draft'' END WHERE state IN (''sending'', ''scheduled'')' WHERE to_regclass('user_data.newsletters') IS NOT NULL \gexec
-- Zgodę na historię ktoś mógł po kopii cofnąć, a jednorazowy kod zużyć, więc nie wracają. Trwające głosowanie dawno minęło.
SELECT 'UPDATE user_data.group_members SET history_at = NULL; UPDATE user_data.friends SET history_at = NULL; DELETE FROM user_data.friend_codes; DELETE FROM user_data.votes WHERE ended_at IS NULL' WHERE to_regclass('user_data.friend_codes') IS NOT NULL \gexec
-- To, co przyjdzie z serwerów w pierwszym pełnym przebiegu, portal mógł już ogłosić przed odtworzeniem. Tak samo premiery do dziś i przesunięte daty.
-- Adres kalendarza ktoś mógł po kopii cofnąć, więc też nie wraca.
SELECT 'SELECT user_data.quiet(NULL); UPDATE user_data.tracking_state SET last_run = now(), quiet_day = current_date; DELETE FROM user_data.calendar_links; DELETE FROM catalog.premiere_moves; UPDATE catalog.vod_checks SET premieres_at = NULL; UPDATE catalog.tvdb_checks SET dates_known = false' WHERE to_regclass('user_data.tracking_state') IS NOT NULL \gexec
-- Avatar ktoś mógł po kopii usunąć albo schować, więc wraca widoczny tylko dla właściciela. Adres zdjęcia Google z kopii jest stary.
SELECT 'UPDATE user_data.preferences SET avatar_visibility = ''me''; DELETE FROM user_data.avatar_downloads' WHERE to_regclass('user_data.avatars') IS NOT NULL \gexec
-- Tak samo subskrypcje: wracają, ale widzi je tylko właściciel.
SELECT 'UPDATE user_data.preferences SET subscription_visibility = ''me''' WHERE to_regclass('user_data.subscriptions') IS NOT NULL \gexec
-- Listę ktoś mógł po kopii schować, a moderator ukryć, więc każda wraca prywatna. Zapisane u innych pokażą się po ponownym udostępnieniu.
SELECT 'UPDATE user_data.lists SET visibility = ''me'', shared_at = NULL' WHERE to_regclass('user_data.lists') IS NOT NULL \gexec
UPDATE availability.instances SET last_revision = last_revision + 1000000;
COMMIT;
SQL
# Wiadomości czekające w kopii mogły już dawno wyjść.
sql -d odtwarzana_secrets -c "DELETE FROM integration.mail_queue WHERE status = 'queued'"

sql <<'SQL'
SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname IN ('filmodex', 'filmodex_secrets') \g /dev/null
BEGIN;
ALTER DATABASE filmodex RENAME TO zastapiona;
ALTER DATABASE filmodex_secrets RENAME TO zastapiona_secrets;
ALTER DATABASE odtwarzana RENAME TO filmodex;
ALTER DATABASE odtwarzana_secrets RENAME TO filmodex_secrets;
COMMIT;
SQL
swapped=1
sql -c "DROP DATABASE zastapiona WITH (FORCE)" -c "DROP DATABASE zastapiona_secrets WITH (FORCE)"

# Starsza kopia ma obrazki w bazie. Wtedy ten krok tylko przygotowuje magazyn, a portal przeniesie je sam po starcie.
echo "Odtwarzam obrazki."
pictures=1
docker compose run --rm migrations >/dev/null 2>&1 || fail "bazy są odtworzone, ale nie udało się ich dostosować do tej wersji portalu. Sprawdź: docker compose run --rm migrations"
sh scripts/pictures.sh restore "$copy" || pictures=0

echo "Uruchamiam portal."
docker compose up -d --wait >/dev/null 2>&1 || fail "dane są odtworzone, ale portal nie wystartował. Sprawdź: docker compose logs"
[ "$pictures" = 1 ] || echo "UWAGA: bazy są odtworzone, ale obrazki nie. Gdy magazyn będzie działał, uruchom: scripts/pictures.sh restore $copy" >&2
echo "Gotowe. Wszyscy muszą zalogować się ponownie, a serwery Jellyfin same uzupełnią dane."
