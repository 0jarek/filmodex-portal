#!/bin/sh
# Tworzy losowe hasła i klucze. Istniejących plików nie zmienia, więc można uruchamiać ponownie.
set -eu
dir="${FILMODEX_SECRETS_DIR:-$(dirname "$0")/../secrets}"
mkdir -p "$dir"
# Folder dostępny tylko dla właściciela. Same pliki muszą być czytelne dla użytkowników w kontenerach.
chmod 700 "$dir"

# Hasła bazy danych.
for name in superuser migrator identity catalog availability user_data search secrets_api secrets_worker backup; do
    file="$dir/db_$name"
    if [ -s "$file" ]; then
        echo "Bez zmian: db_$name"
    else
        head -c 32 /dev/urandom | od -An -vtx1 | tr -d ' \n' > "$file"
        chmod 644 "$file"
        echo "Utworzono: db_$name"
    fi
done

# Jednorazowy kod do utworzenia pierwszego administratora.
if [ ! -s "$dir/setup_code" ]; then
    head -c 16 /dev/urandom | od -An -vtx1 | tr -d ' \n' > "$dir/setup_code"
    echo "Utworzono: setup_code"
fi
# Klucz szyfrujący sekrety w bazie, w postaci wersja:klucz.
if [ ! -s "$dir/api_encryption_keys" ]; then
    key="$(head -c 32 /dev/urandom | base64)"
    [ "${#key}" = 44 ] || { echo "Nie udało się wylosować klucza" >&2; exit 1; }
    echo "v1:$key" > "$dir/api_encryption_keys"
    echo "Utworzono: api_encryption_keys"
fi
# Klucz, którym tylko worker odczytuje hasło SMTP i kolejkę poczty.
if [ ! -s "$dir/worker_encryption_key" ]; then
    head -c 32 /dev/urandom | base64 > "$dir/worker_encryption_key"
    echo "Utworzono: worker_encryption_key"
fi
# Puste, dopóki ich nie użyjesz: konto testowe, token Cloudflare Tunnel i klucze do S3.
for name in test_admin tunnel_token s3_access_key s3_secret_key; do
    [ -e "$dir/$name" ] || : > "$dir/$name"
done
chmod 644 "$dir/setup_code" "$dir/api_encryption_keys" "$dir/worker_encryption_key" "$dir/test_admin" "$dir/tunnel_token" "$dir/s3_access_key" "$dir/s3_secret_key"
# Domyślny folder na kopie. Bez tego utworzyłby go Docker, jako root, i portal nie mógłby w nim pisać.
mkdir -p "$(dirname "$0")/../backup"
