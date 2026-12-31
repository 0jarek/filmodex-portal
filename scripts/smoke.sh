#!/bin/sh
# Sprawdza cały zestaw kontenerów na czystej, tymczasowej bazie i sprząta po sobie.
# Nie dotyka zwykłej instalacji: ma własną nazwę projektu, sekrety i port.
set -eu
cd "$(dirname "$0")/.."
# Dwie próby naraz podmieniałyby sobie obrazy i kontenery, więc druga czeka.
if command -v flock >/dev/null; then
    exec 9>>/tmp/filmodex-smoke.lock
    flock -n 9 || { echo "Czekam na koniec innej próby."; flock 9; }
fi
FILMODEX_SECRETS_DIR="$(mktemp -d)"
FILMODEX_PORT=0 # Docker wybierze wolny port
FILMODEX_FRONT_PREFIX=172.30.88
FILMODEX_EDGE_PREFIX=172.30.91
COMPOSE_PROJECT_NAME=filmodex-smoke
COMPOSE_PROFILES=
# Osobne obrazy, żeby test nie podmieniał wersji używanej przez zwykłą instalację.
FILMODEX_IMAGES=filmodex-
FILMODEX_TAG=smoke
export FILMODEX_IMAGES
FILMODEX_PUBLIC_URL=
FILMODEX_TEST_ADMIN=1
FILMODEX_BACKUP_DIR="$FILMODEX_SECRETS_DIR/kopie"
FILMODEX_BACKUP_KEEP=2
export COMPOSE_PROJECT_NAME COMPOSE_PROFILES FILMODEX_EDGE_PREFIX FILMODEX_BACKUP_DIR FILMODEX_BACKUP_KEEP
export FILMODEX_TAG FILMODEX_SECRETS_DIR FILMODEX_PORT FILMODEX_FRONT_PREFIX FILMODEX_PUBLIC_URL FILMODEX_TEST_ADMIN
compose() { docker compose "$@"; }
cleanup() {
    code=$?
    [ "$code" = 0 ] || compose logs --tail 30 || true
    docker rm -f filmodex-smoke-mail filmodex-smoke-tmdb >/dev/null 2>&1 || true
    compose down -v --timeout 3 >/dev/null 2>&1 || true
    rm -rf "$FILMODEX_SECRETS_DIR"
    exit "$code"
}
trap cleanup EXIT
fail() { echo "BŁĄD: $1" >&2; exit 1; }

# Worker ma pytać atrapę zamiast prawdziwych usług.
printf 'services: { worker: { environment: { Tmdb__BaseUrl: "http://filmodex-smoke-tmdb:8080/3/", Tmdb__ImageUrl: "http://filmodex-smoke-tmdb:8080/t/p/", Tvdb__BaseUrl: "http://filmodex-smoke-tmdb:8080/v4/", Mdblist__BaseUrl: "http://filmodex-smoke-tmdb:8080/mdblist/", Imdb__FileUrl: "http://filmodex-smoke-tmdb:8080/title.ratings.tsv.gz", Imdb__MinRows: "3" } } }\n' >"$FILMODEX_SECRETS_DIR/atrapa.yaml"
COMPOSE_FILE="compose.yaml:compose.build.yaml:$FILMODEX_SECRETS_DIR/atrapa.yaml"
export COMPOSE_FILE

sh scripts/init-secrets.sh >/dev/null
mkdir "$FILMODEX_BACKUP_DIR"
printf 'smoke-test\nabc\n' > "$FILMODEX_SECRETS_DIR/test_admin"
compose up -d --build --scale api=2 --scale worker=2 --wait --wait-timeout 120
echo "OK: wszystkie usługi zdrowe, w tym dwie repliki API i dwa workery"
url="http://$(compose port web 8080)"

[ "$(curl -fsS "$url/api/info")" = '{"name":"Filmodex"}' ] || fail "API przez WWW"
curl -fsS "$url/" | grep -q 'id="root"' || fail "strona WWW"
echo "OK: WWW i API odpowiadają"

for service in db api worker web backup; do
    [ "$(compose exec -T "$service" id -u)" != 0 ] || fail "$service działa jako root"
    compose exec -T "$service" sh -c 'touch /proba' 2>/dev/null && fail "$service może pisać do swojego systemu plików"
    [ "$(compose exec -T "$service" sh -c "grep CapEff /proc/self/status | tr -dc '0-9a-f' | sed 's/^[a-f]*//'" | tr -d 0)" = "" ] || fail "$service ma zbędne uprawnienia"
    docker inspect "$(compose ps -q "$service" | head -1)" --format '{{.HostConfig.Memory}} {{index .HostConfig.LogConfig.Config "max-size"}}' \
        | grep -qE '^[1-9][0-9]+ 10m$' || fail "$service nie ma limitu pamięci lub rotacji logów"
done
echo "OK: baza, api, worker, web i kopie bez roota i zbędnych uprawnień, system plików tylko do odczytu, limit pamięci, rotacja logów"

secrets="$(compose exec -T worker ls /run/secrets | sort | tr '\n' ' ')"
[ "$secrets" = "db_availability db_catalog db_secrets_worker s3_access_key s3_secret_key worker_encryption_key " ] || fail "sekrety workera: $secrets"
secrets="$(compose exec -T api ls /run/secrets)" || fail "nie widać sekretów API"
echo "$secrets" | grep -qE 'migrator|superuser|worker' && fail "API ma cudzy sekret"
[ "$(compose exec -T backup ls /run/secrets | tr '\n' ' ')" = "db_backup s3_access_key s3_secret_key " ] || fail "proces kopii ma cudzy sekret"
compose exec -T web getent hosts db >/dev/null && fail "WWW widzi bazę"
echo "OK: każdy kontener ma tylko swoje sekrety, a WWW nie widzi bazy"

# Do Internetu wychodzi tylko worker. Nazwa z Internetu ma się u reszty nawet nie rozwiązać.
out='timeout 5 bash -c "exec 3<>/dev/tcp/1.1.1.1/443" 2>/dev/null || timeout 6 getent hosts example.org'
for service in db api backup; do
    compose exec -T "$service" bash -c "$out" >/dev/null 2>&1 && fail "$service wychodzi do Internetu"
done
compose exec -T web sh -c 'nc -z -w 5 1.1.1.1 443 || timeout 6 nslookup example.org' >/dev/null 2>&1 && fail "WWW wychodzi do Internetu"
compose exec -T worker bash -c "$out" >/dev/null 2>&1 || echo "UWAGA: worker też nie ma Internetu, więc sprawdź połączenie komputera"
echo "OK: baza, API, WWW i kopie nie mają wyjścia do Internetu"

python3 scripts/smoke_api.py "$url" start "$FILMODEX_SECRETS_DIR/stan" || fail "scenariusz API"
docker kill -s KILL "$(compose ps -q worker | head -1)" >/dev/null
python3 scripts/smoke_api.py "$url" import "$FILMODEX_SECRETS_DIR/stan" || fail "import"

# Atrapa poczty w tej samej sieci, z której worker wychodzi na zewnątrz. Nic nie opuszcza komputera.
docker run -d --rm --name filmodex-smoke-mail --network filmodex-smoke_outbound -p 127.0.0.1:0:8025 axllent/mailpit:v1.29 >/dev/null
FILMODEX_MAIL_URL="http://$(docker port filmodex-smoke-mail 8025)" \
    python3 scripts/smoke_api.py "$url" accounts "$FILMODEX_SECRETS_DIR/stan" || fail "konta i poczta"
# Powiadomienia czekają kilka minut na następne zdarzenia. Tu cofamy ich godzinę zamiast czekać.
compose exec -T db psql -qU postgres -d filmodex -c "UPDATE user_data.notices SET created_at = created_at - interval '2 hours'" || fail "czas powiadomień"
FILMODEX_MAIL_URL="http://$(docker port filmodex-smoke-mail 8025)" \
    python3 scripts/smoke_api.py "$url" notices "$FILMODEX_SECRETS_DIR/stan" || fail "powiadomienia"
compose logs 2>&1 | grep -qF "$(cat "$FILMODEX_SECRETS_DIR/wypis")" && fail "znak z linku do wyłączania maili w logach"
compose logs 2>&1 | grep -qF "$(cat "$FILMODEX_SECRETS_DIR/wypis_newsletter")" && fail "znak z linku do wypisania się z newslettera w logach"
echo "OK: znaku z linku do wyłączania maili nie ma w logach"
docker rm -f filmodex-smoke-mail >/dev/null

cat >"$FILMODEX_SECRETS_DIR/tmdb.conf" <<'EOF'
pid /tmp/nginx.pid;
events {}
http {
    access_log /dev/stdout;
    server {
        listen 8080;
        default_type application/json;
        location /3/find/ { return 200 '{"movie_results":[{"id":7}],"tv_results":[{"id":8}]}'; }
        location = /3/authentication { return 200 '{"success":true}'; }
        location /3/discover/ { return 200 '{"page":1,"results":[],"total_pages":1}'; }
        location = /3/movie/909090 { return 200 '{"id":909090,"title":"Film z atrapy","original_language":"pl","release_date":"2020-01-01","poster_path":"/logo.png"}'; }
        location ~ ^/3/movie/[0-9]+$ { return 200 '{"id":7,"vote_average":7.46,"vote_count":321,"belongs_to_collection":{"id":70,"name":"Seria z atrapy"},"credits":{"cast":[{"id":71,"name":"Osoba z atrapy","character":"Latarnik","order":0,"profile_path":"/logo.png"}],"crew":[{"id":71,"name":"Osoba z atrapy","job":"Director","profile_path":"/logo.png"}]},"videos":{"results":[{"site":"YouTube","type":"Trailer","official":true,"iso_639_1":"pl","key":"zwiastun_01"}]},"watch/providers":{"results":{"PL":{"flatrate":[{"provider_name":"Serwis z atrapy","logo_path":"/logo.png"}]}}}}'; }
        location = /3/person/71 { return 200 '{"id":71,"name":"Osoba z atrapy","known_for_department":"Acting","birthday":"1970-02-03","profile_path":"/logo.png","translations":{"translations":[{"iso_639_1":"pl","data":{"biography":"Opis osoby z atrapy."}}]}}'; }
        location = /3/collection/70 { return 200 '{"id":70,"name":"Seria z atrapy","parts":[{"id":7,"title":"Pierwsza","release_date":"2001-01-01"},{"id":9,"title":"Brakująca","release_date":"2003-01-01"}]}'; }
        location ~ ^/3/tv/[0-9]+$ { return 200 '{"id":8,"vote_average":8.2,"vote_count":99,"number_of_seasons":2,"number_of_episodes":16,"external_ids":{"tvdb_id":81},"production_countries":[{"iso_3166_1":"JP","name":"Japan"}],"watch/providers":{"results":{"PL":{"rent":[{"provider_name":"Serwis z atrapy"}]}}}}'; }
        location = /v4/login { return 200 '{"status":"success","data":{"token":"token-smoke-tvdb"}}'; }
        location ~ ^/v4/series/[0-9]+/episodes/default/(pol|eng)$ {
            if ($http_authorization != "Bearer token-smoke-tvdb") { return 401 '{}'; }
            return 200 '{"data":{"series":{"status":{"name":"Ended"}},"episodes":[{"seasonNumber":1,"number":1,"aired":"2020-01-01","name":"Pierwszy z TVDB"},{"seasonNumber":77,"number":5,"aired":"2020-02-01","name":"Brakujący z TVDB"}]},"links":{"next":null}}';
        }
        location = /title.ratings.tsv.gz { alias /srv/oceny.tsv.gz; }
        location /mdblist/ {
            if ($arg_apikey != "klucz-mdblist-smoke-0123") { return 401 '{}'; }
            error_page 405 =200 /oceny.json;
            return 405;
        }
        location = /mdblist/user {
            add_header x-ratelimit-limit 1000;
            add_header x-ratelimit-remaining 990;
            return 200 '{"user_id":1}';
        }
        location = /oceny.json {
            add_header x-ratelimit-limit 1000;
            add_header x-ratelimit-remaining 989;
            alias /srv/oceny.json;
        }
        location = /t/p/w154/logo.png { alias /srv/logo.png; }
        location = /t/p/w185/logo.png { alias /srv/logo.png; }
        location = /t/p/h632/logo.png { alias /srv/logo.png; }
        location = /t/p/w342/logo.png { alias /srv/logo.png; }
    }
}
EOF
# Zwykły kolorowy kwadrat zamiast cudzego logo.
python3 - "$FILMODEX_SECRETS_DIR/logo.png" <<'EOF'
import struct, sys, zlib
chunk = lambda kind, data: struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
open(sys.argv[1], "wb").write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 154, 154, 8, 2, 0, 0, 0))
    + chunk(b"IDAT", zlib.compress((b"\0" + b"\x20\x80\x90" * 154) * 154)) + chunk(b"IEND", b""))
EOF
# Oceny tytułów z atrapy pluginu, w tej samej postaci co z IMDb i MDBList.
python3 - "$FILMODEX_SECRETS_DIR" <<'EOF'
import gzip, json, sys
numbers = range(1, 1000)
with gzip.open(sys.argv[1] + "/oceny.tsv.gz", "wt", newline="\n") as file:
    file.write("tconst\taverageRating\tnumVotes\n" + "".join(f"tt9{number:07}\t{5 + number % 40 / 10}\t{number * 1000}\n" for number in numbers))
json.dump([{"ids": {"tmdb": 90000000 + number}, "ratings": [{"source": "imdb", "value": 1.1, "score": 11, "votes": 5}, {"source": "tomatoes", "value": 93, "score": 93, "votes": 210}]}
           for number in reversed(numbers)], open(sys.argv[1] + "/oceny.json", "w"))
EOF
chmod 644 "$FILMODEX_SECRETS_DIR/logo.png" "$FILMODEX_SECRETS_DIR/oceny.tsv.gz" "$FILMODEX_SECRETS_DIR/oceny.json"
start_tmdb() {
    docker run -d --name filmodex-smoke-tmdb --network filmodex-smoke_outbound -v "$FILMODEX_SECRETS_DIR/tmdb.conf:/etc/nginx/nginx.conf:ro" \
        -v "$FILMODEX_SECRETS_DIR/logo.png:/srv/logo.png:ro" -v "$FILMODEX_SECRETS_DIR/oceny.json:/srv/oceny.json:ro" -v "$FILMODEX_SECRETS_DIR/oceny.tsv.gz:/srv/oceny.tsv.gz:ro" \
        --entrypoint nginx filmodex-web:smoke -g 'daemon off;' >/dev/null
}
start_tmdb
python3 scripts/smoke_api.py "$url" vod "$FILMODEX_SECRETS_DIR/stan" || fail "serwisy VOD"
docker logs filmodex-smoke-tmdb 2>&1 | grep -q 'api_key=klucz-smoke' || fail "atrapa TMDB nie dostała klucza"
compose logs >"$FILMODEX_SECRETS_DIR/logi_klucze" 2>&1 || fail "nie udało się odczytać logów"
grep -qE 'klucz-smoke|klucz-tvdb-smoke|klucz-mdblist-smoke|token-smoke' "$FILMODEX_SECRETS_DIR/logi_klucze" && fail "klucz albo token w logach portalu"
echo "OK: kluczy TMDB, TVDB i MDBList nie ma w logach żadnego kontenera"
docker rm -f filmodex-smoke-tmdb >/dev/null

FILMODEX_PUBLIC_URL=https://example.org compose run --rm --no-deps -T api >"$FILMODEX_SECRETS_DIR/odmowa" 2>&1 \
    && fail "API wystartowało z kontem testowym i publicznym adresem"
grep -q "Testowy administrator nie może" "$FILMODEX_SECRETS_DIR/odmowa" || fail "inny powód odmowy startu"
echo "OK: konto testowe i publiczny adres wykluczają się"

FILMODEX_TEST_ADMIN=0
compose down --timeout 3 >/dev/null 2>&1
compose up -d --scale api=2 --wait --wait-timeout 120 >/dev/null 2>&1 || fail "ponowny start"
python3 scripts/smoke_api.py "http://$(compose port web 8080)" restart "$FILMODEX_SECRETS_DIR/stan" || fail "stan po restarcie"
compose exec -T api dotnet Filmodex.Api.dll disable-mfa widz@example.test >/dev/null || fail "polecenie disable-mfa"
python3 scripts/smoke_api.py "http://$(compose port web 8080)" rescue "$FILMODEX_SECRETS_DIR/stan" || fail "stan po disable-mfa"
url="http://$(compose port web 8080)"
curl -fsS -H "Referer: $url/search?q=slad-strony" "$url/api/info?q=slad-frazy" >/dev/null
curl -sS -o /dev/null -w '%{redirect_url}' "$url/api/google/callback?state=x&code=slad-kodu" | grep -q '/google#google_failed' || fail "powrót z Google"
for path in api/calendar/feed API/Calendar/Feed api/unsubscribe API/Unsubscribe; do curl -sS -o /dev/null "$url/$path/slad-kalendarza.ics"; done
compose logs web >"$FILMODEX_SECRETS_DIR/logi" 2>&1
grep -q 'GET /api/info"' "$FILMODEX_SECRETS_DIR/logi" || fail "logi WWW"
# Bez API nginx zgłasza błąd, a jego zwykły zapis zawiera cały adres.
compose stop --timeout 3 api >/dev/null 2>&1
curl -sS -o /dev/null -w '%{http_code}' "$url/api/movies/phrase?q=slad-awarii" | grep -q '^50' || fail "odpowiedź bez API"
curl -sS -o /dev/null -w '%{http_code}' "$url/api/calendar/feed/slad-kalendarza.ics" | grep -q '^50' || fail "kalendarz bez API"
compose start api >/dev/null 2>&1
compose up -d --scale api=2 --wait --wait-timeout 120 >/dev/null 2>&1 || fail "ponowny start API"
compose logs >"$FILMODEX_SECRETS_DIR/logi_wszystkie" 2>&1
grep -qE 'slad-(frazy|strony|awarii)|fraza-ze-smoke' "$FILMODEX_SECRETS_DIR/logi_wszystkie" && fail "szukana fraza w logach"
echo "OK: w logach nie widać, czego ktoś szuka"
grep -q 'slad-kalendarza' "$FILMODEX_SECRETS_DIR/logi_wszystkie" && fail "prywatny adres kalendarza w logach"
echo "OK: prywatnego adresu kalendarza nie ma w logach"
grep -q 'slad-kodu' "$FILMODEX_SECRETS_DIR/logi" && fail "kod z Google w logach WWW"
echo "OK: podrobiony powrót z Google odrzucony, a kodu nie ma w logach"
grep -q '/api/watchlist' "$FILMODEX_SECRETS_DIR/logi" || fail "logi listy"
grep '/api/watchlist' "$FILMODEX_SECRETS_DIR/logi" | grep -qE '[0-9a-f]{8}-[0-9a-f]{4}-' && fail "film z listy w logach WWW"
echo "OK: w logach nie widać, jaki film ktoś dodał do listy"

# Tunel: udajemy kontener cloudflared pod jego adresem. Prawdziwego Cloudflare tu nie ma.
cloudflared() {
    docker run --rm --network filmodex-smoke_edge --ip 172.30.91.250 --entrypoint sh filmodex-web:smoke -c "$1" 2>&1 || true
}
try='for n in $(seq 11); do wget -S -O /dev/null --header "CF-Connecting-IP: $IP" --header "Content-Type: application/json" --post-data "{}" http://web:8080/api/setup; done'
cloudflared "IP=203.0.113.7; $try" | grep -q ' 503 ' || fail "tunel wpuszcza bez publicznego adresu"
echo "OK: tunel nie wpuszcza, dopóki nie ma publicznego adresu https"
FILMODEX_PUBLIC_URL=https://filmodex.example.org compose up -d --scale api=2 --wait --wait-timeout 120 >/dev/null 2>&1 || fail "start z publicznym adresem"
cloudflared "IP=203.0.113.7; $try" >"$FILMODEX_SECRETS_DIR/tunel"
[ "$(grep -c 'server returned error: HTTP/1.1 429' "$FILMODEX_SECRETS_DIR/tunel")" = 1 ] || fail "limit prób przez tunel"
cloudflared 'wget -S -O /dev/null --header "X-Forwarded-Proto: https" http://web:8080/' | grep -qi 'strict-transport-security: max-age' || fail "brak HSTS przez tunel"
cloudflared "IP=203.0.113.8; $try" | grep -m1 'HTTP/1.1' | grep -q 429 && fail "osoby za tunelem mają wspólny limit"
url="http://$(compose port web 8080)"
for n in $(seq 11); do last="$(curl -s -o /dev/null -w '%{http_code}' -H "CF-Connecting-IP: 198.51.100.$n" -H 'Content-Type: application/json' -d '{}' "$url/api/setup")"; done
[ "$last" = 429 ] || fail "zmyślony CF-Connecting-IP spoza tunelu omija limit"
curl -sI -H 'X-Forwarded-Proto: https' "$url/" | grep -qi strict-transport && fail "HSTS bez HTTPS"
echo "OK: tunel podaje prawdziwy adres klienta, a spoza tunelu nagłówek nic nie daje"

# Kopia, nowa pusta instalacja z innymi hasłami bazy i tymi samymi kluczami, odtworzenie.
step() { python3 scripts/smoke_api.py "http://$(compose port web 8080)" "$1" "$FILMODEX_SECRETS_DIR/stan" || fail "etap $1"; }
step before_backup
compose logs web >"$FILMODEX_SECRETS_DIR/logi" 2>&1
grep -q 'POST /api/lists/read' "$FILMODEX_SECRETS_DIR/logi" || fail "logi własnych list"
grep -qF "$(cat "$FILMODEX_SECRETS_DIR/lista")" "$FILMODEX_SECRETS_DIR/logi" && fail "numer własnej listy w logach WWW"
echo "OK: numeru własnej listy nie ma w logach"
sh scripts/backup.sh >/dev/null || fail "kopia"
copy="$(ls -d "$FILMODEX_BACKUP_DIR"/filmodex-*)"
step auto_backup
auto="$(dirname "$(ls "$FILMODEX_BACKUP_DIR"/filmodex-*/portal.json)")"
[ -z "$(find "$FILMODEX_BACKUP_DIR" -mindepth 1 -perm /077)" ] || fail "kopię może czytać ktoś inny"
cat "$FILMODEX_SECRETS_DIR/api_encryption_keys" | cut -d: -f2 | grep -rqaFf - "$FILMODEX_BACKUP_DIR" && fail "klucz jest w kopii"
for made in "$copy" "$auto"; do
    compose exec -T db pg_restore --file=- <"$made/filmodex.dump" >"$FILMODEX_SECRETS_DIR/zrzut.sql" || fail "odczyt kopii"
    grep -q 'Osoba z atrapy' "$FILMODEX_SECRETS_DIR/zrzut.sql" || fail "w kopii nie ma osób"
    if grep -q 'Opis osoby z atrapy' "$FILMODEX_SECRETS_DIR/zrzut.sql"; then fail "w kopii jest biografia"; fi
done
rm "$FILMODEX_SECRETS_DIR/zrzut.sql"
echo "OK: kopia tylko dla właściciela, bez kluczy i bez biografii"
[ -s "$copy/obrazki.sha256" ] && [ -s "$auto/obrazki.sha256" ] || fail "kopia nie ma listy obrazków"
(cd "$FILMODEX_BACKUP_DIR" && sha256sum --check --quiet "$copy/obrazki.sha256" "$auto/obrazki.sha256") || fail "obrazki w kopii"
[ "$(compose exec -T db psql -qAt -U postgres filmodex -c "SELECT count(*) FROM catalog.pictures WHERE stored_at IS NULL")" = 0 ] || fail "obrazki, których nie ma w magazynie"
echo "OK: obrazki są obok kopii i mają dobre skróty"
step after_backup

cp -r "$copy" "$FILMODEX_BACKUP_DIR/uszkodzona"
printf x >>"$FILMODEX_BACKUP_DIR/uszkodzona/filmodex.dump"
sh scripts/restore.sh "$FILMODEX_BACKUP_DIR/uszkodzona" --tak >/dev/null 2>&1 && fail "przyjęto uszkodzoną kopię"
(cd "$FILMODEX_BACKUP_DIR/uszkodzona" && head -c 100000 ../"$(basename "$copy")"/filmodex.dump >filmodex.dump && sha256sum filmodex.dump filmodex_secrets.dump klucze.sha256 >SHA256SUMS)
sh scripts/restore.sh "$FILMODEX_BACKUP_DIR/uszkodzona" --tak >/dev/null 2>&1 && fail "przyjęto urwaną kopię"
curl -fsS "http://$(compose port web 8080)/api/info" >/dev/null || fail "portal nie wrócił po nieudanym odtworzeniu"
echo "OK: uszkodzona kopia odrzucona, dane i portal bez zmian"

# Dalej używamy kopii z panelu, bo skrypt ma ją odtworzyć tak samo jak swoją.
cp -r "$auto" "$FILMODEX_SECRETS_DIR/odlozona"
cp -r "$FILMODEX_BACKUP_DIR/obrazki" "$FILMODEX_SECRETS_DIR/obrazki"
copy="$FILMODEX_SECRETS_DIR/odlozona"
sleep 1 && sh scripts/backup.sh >/dev/null && sleep 1 && FILMODEX_BACKUP_KEEP=3 sh scripts/backup.sh >/dev/null
[ "$(ls -d "$FILMODEX_BACKUP_DIR"/filmodex-* | wc -l)" = 4 ] && [ -d "$auto" ] && [ -d "$FILMODEX_BACKUP_DIR/uszkodzona" ] || fail "rotacja kopii"
echo "OK: rotacja zostawia zadaną liczbę kopii i nie rusza kopii z panelu ani innych folderów"

compose down -v --timeout 3 >/dev/null 2>&1
rm "$FILMODEX_SECRETS_DIR"/db_* "$FILMODEX_SECRETS_DIR/setup_code"
mv "$FILMODEX_SECRETS_DIR/api_encryption_keys" "$FILMODEX_SECRETS_DIR/klucz"
sh scripts/init-secrets.sh >/dev/null
sh scripts/restore.sh "$copy" --tak 2>&1 | grep -q 'inne klucze' || fail "przyjęto kopię z innymi kluczami"
mv "$FILMODEX_SECRETS_DIR/klucz" "$FILMODEX_SECRETS_DIR/api_encryption_keys"
sh scripts/restore.sh "$copy" --tak || fail "odtworzenie"
restored="$(compose exec -T api find /pictures -name '*.webp' | wc -l)"
[ "$restored" -ge "$(wc -l <"$copy/obrazki.sha256")" ] && [ "$restored" -gt 0 ] || fail "po odtworzeniu brakuje obrazków: $restored"
echo "OK: obrazki wróciły z kopii"
# Atrapa TMDB jest potrzebna jeszcze raz, bo biografii w kopii nie ma.
start_tmdb
# Kopia powstała, gdy atrapy już nie było, więc pamięta przerwę po nieudanych pytaniach.
compose exec -T db psql -qAt -U postgres filmodex -c "UPDATE catalog.vod_settings SET paused_until = NULL RETURNING 'Przerwa z kopii: ' || coalesce((old.paused_until - now())::text, 'brak') || ', ' || coalesce(old.error, 'bez błędu')"
consents=$(compose exec -T db psql -qAt -U postgres filmodex -c "SELECT count(*) || ' ' || count(history_at) FROM user_data.group_members")
[ "$consents" = "2 0" ] || fail "zgody na historię wróciły z kopii: $consents"
echo "OK: osoby w grupie wróciły z kopii, a zgody na historię nie"
tracked=$(compose exec -T db psql -qAt -U postgres filmodex -c "SELECT (SELECT count(*) FROM user_data.tracks) || ' ' || (SELECT count(*) FROM user_data.calendar_links) || ' ' || (SELECT count(*) FROM user_data.notices WHERE kind IN ('premiere', 'tracked_here'))")
[ "$tracked" = "1 0 0" ] || fail "śledzone, adresy kalendarza i powiadomienia po odtworzeniu: $tracked"
echo "OK: śledzone wróciły z kopii, a adres kalendarza i stare premiery nie"
avatars=$(compose exec -T db psql -qAt -U postgres filmodex -c "SELECT count(*) || ' ' || coalesce(string_agg(p.avatar_visibility, ','), '') FROM user_data.avatars JOIN user_data.preferences p USING (user_id) WHERE image IS NOT NULL")
[ "$avatars" = "1 me" ] || fail "avatar po odtworzeniu: $avatars"
echo "OK: avatar wrócił z kopii, ale widzi go tylko właściciel"
icons=$(compose exec -T db psql -qAt -U postgres filmodex -c "SELECT count(*) = (SELECT count(*) FROM availability.instances) AND count(image) = 1 FROM availability.server_icons")
[ "$icons" = "t" ] || fail "ikony serwerów po odtworzeniu: $icons"
echo "OK: ikony serwerów wróciły z kopii"
signs=$(compose exec -T db psql -qAt -U postgres filmodex -c "SELECT string_agg(source, ',') FROM catalog.rating_signs")
[ "$signs" = "imdb" ] || fail "obrazki źródeł ocen po odtworzeniu: $signs"
echo "OK: obrazek źródła ocen wrócił z kopii"
subscriptions=$(compose exec -T db psql -qAt -U postgres filmodex -c "SELECT (SELECT count(*) FROM user_data.subscriptions) || ' ' || (SELECT count(*) FROM user_data.preferences WHERE subscription_visibility <> 'me')")
[ "$subscriptions" = "1 0" ] || fail "subskrypcje po odtworzeniu: $subscriptions"
echo "OK: subskrypcja wróciła z kopii, ale widzi ją tylko właściciel"
step restored
docker rm -f filmodex-smoke-tmdb >/dev/null
echo "OK: portal odtworzony z kopii z panelu"
echo "SMOKE OK"
