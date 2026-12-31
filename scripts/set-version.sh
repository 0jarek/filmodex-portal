#!/bin/sh
# Ustawia wersję w stopce strony. Uruchom przed budowaniem obrazów: sh scripts/set-version.sh 0.9.1
set -eu
cd "$(dirname "$0")/.."
echo "${1:-}" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+(-[a-z0-9.]+)?$' || { echo "Podaj wersję, na przykład 0.9.1" >&2; exit 1; }
printf '{ "version": "%s", "released": "%s" }\n' "$1" "$(date -u +%Y-%m-%dT%H:%M:00Z)" > web/src/version.json
cat web/src/version.json
