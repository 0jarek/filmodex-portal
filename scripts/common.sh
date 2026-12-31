# Wspólne funkcje backup.sh i restore.sh. Uruchamiane z folderu portal.

fail() { echo "BŁĄD: $1" >&2; exit 1; }

# Ustawienie ze środowiska, potem z pliku .env, potem wartość domyślna.
setting() {
    eval "value=\${$1:-}"
    [ -n "$value" ] || value="$(sed -n "s/^$1=//p" .env 2>/dev/null | tail -n 1 | tr -d "\"'\r")"
    echo "${value:-$2}"
}

# Skróty kluczy szyfrujących. Pozwalają sprawdzić, czy klucze pasują do kopii, ale nie da się z nich odtworzyć kluczy.
key_marks() {
    keys="$(setting FILMODEX_SECRETS_DIR ./secrets)"
    for key in api_encryption_keys worker_encryption_key; do
        [ -s "$keys/$key" ] || fail "brak klucza $key w folderze $keys"
        while read -r line || [ -n "$line" ]; do
            [ -z "$line" ] || printf '%s' "$line" | sha256sum | cut -d ' ' -f 1
        done <"$keys/$key"
    done
}
