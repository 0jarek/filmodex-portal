#!/bin/sh
# Przenosi obrazki portalu między folderem a S3 i odtwarza je z kopii. Portal może w tym czasie działać.
# Każde polecenie można przerwać i uruchomić jeszcze raz. Gotowe pliki pomija.
#   scripts/pictures.sh copy folder s3     kopiuje brakujące obrazki z folderu do S3 (albo odwrotnie: copy s3 folder)
#   scripts/pictures.sh delete folder      usuwa obrazki z miejsca, którego portal już nie używa (albo: delete s3)
#   scripts/pictures.sh restore backup/filmodex-RRRRMMDD-GGMMSS
set -eu
start="$PWD"
cd "$(dirname "$0")/.."
. scripts/common.sh

portal() { docker compose run --rm --no-deps -T api pictures "$@"; }
case "$*" in
    "copy folder s3" | "copy s3 folder" | "delete folder" | "delete s3") portal "$@" </dev/null ;;
    "restore "?*)
        case "$2" in /*) copy="$2" ;; *) copy="$start/$2" ;; esac
        [ -f "$copy/SHA256SUMS" ] || fail "to nie jest folder kopii: $copy"
        # Obrazki są obok kopii, a gdy przeniesiono sam jej folder, w miejscu na kopie.
        root="$(dirname "$copy")"
        [ -d "$root/obrazki" ] || root="$(setting FILMODEX_BACKUP_DIR ./backup)"
        list="$(mktemp)"
        trap 'rm -f "$list"' EXIT
        trap 'exit 1' INT TERM
        all=0
        if [ -f "$copy/obrazki.sha256" ]; then
            (cd "$copy" && grep '  obrazki.sha256$' SHA256SUMS | sha256sum --check --quiet) || fail "lista obrazków w kopii jest uszkodzona"
            all="$(grep -c . "$copy/obrazki.sha256")" || all=0
            cut -c67- "$copy/obrazki.sha256" | grep -E '^obrazki/[0-9a-f-]{36}/[0-9a-f]{2}/[0-9a-f]{64}[.]webp$' | while read -r file; do
                [ ! -f "$root/$file" ] || echo "$file"
            done >"$list" || true
        fi
        found="$(grep -c . "$list")" || found=0
        [ "$found" = "$all" ] || echo "UWAGA: obok kopii brakuje $((all - found)) obrazków z listy" >&2
        if [ "$found" = 0 ]; then tar -cf - -T /dev/null; else tar -C "$root" -cf - -T "$list"; fi | portal receive
        ;;
    *) sed -n 's/^#   //p' "$0"; exit 2 ;;
esac
