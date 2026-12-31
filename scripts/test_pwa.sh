#!/bin/sh
# Sprawdza aplikację instalowaną z przeglądarki w prawdziwym Chromium: nagłówki, manifest, stronę „Brak połączenia”, zmianę wersji,
# wylogowanie i wycofanie service workera. Ma własne kontenery i atrapę API, więc nie dotyka działającego portalu.
# Potrzebuje Dockera, Node 22 i zainstalowanych paczek w web/ (npm ci).
set -eu
cd "$(dirname "$0")/.."
name="filmodex-pwa-$$"
port="${PWA_TEST_PORT:-5140}"
browser="${PWA_TEST_BROWSER_PORT:-9340}"
work="$(mktemp -d)"
clean() {
    docker rm -f "$name-web" "$name-api" "$name-browser" >/dev/null 2>&1 || true
    docker network rm "$name" >/dev/null 2>&1 || true
    rm -rf "$work"
}
trap clean EXIT INT TERM

# Dwie wersje i trzecia bez service workera. Druga różni się tekstem.
mkdir "$work/source"
cp -r web/index.html web/offline.html web/package.json web/tsconfig.json web/vite.config.ts web/pwa web/src "$work/source/"
ln -s "$PWD/web/node_modules" "$work/source/node_modules"
build() { (cd "$work/source" && SERVICE_WORKER="$2" npx vite build --logLevel error --outDir "$work/$1" --emptyOutDir); }
build first on
sed -i 's/Sprawdź Internet albo/Wersja druga. Sprawdź Internet albo/' "$work/source/offline.html"
build second on
build off off
mkdir "$work/www"
cp -r "$work/first/." "$work/www/"
chmod -R a+rX "$work"

docker network create "$name" >/dev/null
docker run -d --name "$name-api" --network "$name" --network-alias api -v "$PWD/scripts/pwa/api.mjs:/api.mjs:ro" node:22-alpine node /api.mjs >/dev/null
docker run -d --name "$name-web" --network "$name" -p "127.0.0.1:$port:8080" -p "127.0.0.1:$browser:9222" -e TUNNEL_ADDRESS=172.30.92.250 -e PUBLIC_URL= \
    -v "$PWD/docker/nginx.conf.template:/etc/nginx/templates/default.conf.template:ro" -v "$work/www:/usr/share/nginx/html:ro" nginxinc/nginx-unprivileged:stable-alpine >/dev/null
# Przeglądarka jest w sieci kontenera web, więc portal ma tam adres localhost, a zmiany innych kontenerów nie przerywają jej pobierania.
docker run -d --name "$name-browser" --network "container:$name-web" --memory 2g chromedp/headless-shell:latest --no-sandbox >/dev/null
node scripts/pwa/test.mjs "http://localhost:$port" "http://127.0.0.1:$browser" "$work" "$name-web" "${1:-}"
