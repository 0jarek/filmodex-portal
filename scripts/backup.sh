#!/bin/sh
# Kopia zapasowa obu baz w jednym folderze i obrazków w folderze obrazki obok, dostępna tylko dla właściciela. Portal działa w tym czasie normalnie.
# Kluczy z folderu secrets w kopii NIE MA. Bez nich nie da się jej w pełni odtworzyć, więc trzymaj je osobno.
# Ustawienia (środowisko albo .env): FILMODEX_BACKUP_DIR, FILMODEX_BACKUP_KEEP (ile kopii zostawić, domyślnie 14).
set -eu
umask 077
cd "$(dirname "$0")/.."
. scripts/common.sh

dir="$(setting FILMODEX_BACKUP_DIR ./backup)"
keep="$(setting FILMODEX_BACKUP_KEEP 14)"
case "$keep" in '' | *[!0-9]* | 0) fail "FILMODEX_BACKUP_KEEP musi być liczbą większą od zera" ;; esac

name="filmodex-$(date +%Y%m%d-%H%M%S)"
mkdir -p "$dir"
[ ! -e "$dir/$name" ] || fail "kopia $name już istnieje"
work="$dir/.w-trakcie-$name"
mkdir "$work"
trap 'rm -rf "$work"' EXIT
trap 'exit 1' INT TERM

# Oba zrzuty ruszają w tej samej chwili. Każdy pokazuje bazę dokładnie z momentu swojego startu.
# Biografie osób są w bazie najwyżej dobę, więc do kopii idzie sama pusta tabela. To samo robi DumpTools.cs.
dump() { docker compose exec -T db pg_dump -U postgres --format=custom --exclude-table-data=catalog.person_biographies "$1" >"$work/$1.dump"; }
dump filmodex & main=$!
dump filmodex_secrets & secrets=$!
ok=1
wait "$main" || ok=0
wait "$secrets" || ok=0
[ "$ok" = 1 ] || fail "nie udało się zapisać kopii"
for base in filmodex filmodex_secrets; do
    docker compose exec -T db pg_restore --list <"$work/$base.dump" >/dev/null || fail "zapisana kopia bazy $base jest uszkodzona"
done

# Obrazki po bazie, żeby nie zabrakło żadnego, na który ona wskazuje. Leżą we wspólnym folderze, więc dochodzą tylko nowe.
# Kontener działa jako właściciel folderu kopii, więc gdy skrypt uruchamia root, musi oddać mu ten podfolder.
[ "$(id -u)" != 0 ] || chown "$(setting FILMODEX_BACKUP_USER 1000:1000)" "$work" || true
# Przed pierwszą aktualizacją do wersji z obrazkami w plikach są one jeszcze w bazie, a stary kontener nie zna tego polecenia.
separate="$(docker compose exec -T db psql -X -At -U postgres -d filmodex -c "SELECT to_regclass('catalog.pictures') IS NOT NULL")"
pictures() { [ "$separate" != t ] || docker compose run --rm --no-deps -T backup pictures "$@" </dev/null 2>/dev/null; }
pictures add "$(basename "$work")" || echo "UWAGA: bazy są zapisane, ale obrazki nie. Sprawdź magazyn obrazków w panelu i zrób kopię jeszcze raz" >&2

key_marks >"$work/klucze.sha256"
(cd "$work" && sha256sum filmodex.dump filmodex_secrets.dump klucze.sha256 $([ ! -f obrazki.sha256 ] || echo obrazki.sha256) >SHA256SUMS)
mv "$work" "$dir/$name"
echo "Kopia gotowa: $dir/$name ($(du -sh "$dir/$name" | cut -f1))"

# Rotacja dopiero po udanej kopii. Usuwa tylko foldery o nazwach nadanych przez ten skrypt.
ls -1 "$dir" | grep -E '^filmodex-[0-9]{8}-[0-9]{6}$' | while read -r copy; do
    # Kopiami z panelu (mają plik portal.json) zajmuje się portal.
    [ -e "$dir/$copy/portal.json" ] || echo "$copy"
done | sort -r | tail -n "+$((keep + 1))" | while read -r old; do
    rm -rf "${dir:?}/$old"
    echo "Usunięto starą kopię: $old"
done
# Obrazki, których nie ma już na liście żadnej kopii.
pictures prune >/dev/null || true
