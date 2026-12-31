#!/usr/bin/env python3
"""Atrapa pluginu Jellyfin do sprawdzania portalu bez Jellyfina.

Rejestracja, podpis, status, rotacja sekretu, import wymyślonych filmów i seriali, zmiany, okładki, łączenie kont, historia i ulubione.
Potrzebuje tylko Pythona 3.
Stan (z sekretem!) zapisuje w pliku dostępnym tylko dla właściciela, domyślnie secrets/atrapa.json.
"""
import argparse
import base64
import hashlib
import hmac
import json
import os
import secrets
import struct
import sys
import time
import urllib.error
import urllib.request
import uuid
import zlib
from pathlib import Path

API = "/api/plugin/v1"
VERSIONS = {"X-Plugin-Version": "0.2.0-atrapa", "X-Jellyfin-Version": "12.4.0"}


def sign(secret, method, target, instance_id, timestamp, nonce, body):
    text = "\n".join([method, target, instance_id, timestamp, nonce, hashlib.sha256(body).hexdigest()])
    return hmac.new(base64.b64decode(secret), text.encode(), hashlib.sha256).hexdigest()


def send(url, method, body=b"", headers=None):
    """Zwraca (kod HTTP, treść jako dict albo None)."""
    request = urllib.request.Request(url, data=body or None, method=method, headers=headers or {})
    if body:
        request.add_header("Content-Type", "application/json")
    try:
        # Prośby o ulubione przychodzą nawet po 45 sekundach.
        with urllib.request.urlopen(request, timeout=60) as response:
            status, text = response.status, response.read()
    except urllib.error.HTTPError as error:
        status, text = error.code, error.read()
    try:
        return status, json.loads(text) if text else None
    except ValueError:
        return status, None


def checked(item):
    """Pozycja z sumą własnej treści, tak jak wysyła ją plugin od wersji 0.8.0."""
    item = {key: value for key, value in item.items() if key != "check"}
    return {**item, "check": hashlib.sha256(json.dumps(item, sort_keys=True).encode()).hexdigest()[:32]}


def total(items):
    """Suma wspólna: wiersze copyId:check po kolei."""
    return hashlib.sha256("".join(sorted(f"{item['copyId']}:{checked(item)['check']}\n" for item in items)).encode()).hexdigest()


class Plugin:
    def __init__(self, url, instance_id, secret, library_id=None, revision=0):
        self.url, self.instance_id, self.secret = url.rstrip("/"), instance_id, secret
        self.library_id, self.revision = library_id or str(uuid.uuid4()), revision

    @classmethod
    def register(cls, url, code, name="Atrapa"):
        body = {"registrationCode": code, "name": name, "jellyfinVersion": VERSIONS["X-Jellyfin-Version"],
                "pluginVersion": VERSIONS["X-Plugin-Version"], "contractVersion": 1}
        status, reply = send(url.rstrip("/") + API + "/register", "POST", json.dumps(body).encode())
        return status, reply, cls(url, reply["instanceId"], reply["secret"]) if status == 201 else None

    def call(self, method, path, body=b"", *, nonce=None, offset=0, signed_path=None):
        target, timestamp = API + path, str(int(time.time()) + offset)
        nonce = nonce or secrets.token_hex(16)
        signature = sign(self.secret, method, signed_path or target, self.instance_id, timestamp, nonce, body)
        return send(self.url + target, method, body, {
            "X-Instance-Id": self.instance_id, "X-Timestamp": timestamp, "X-Nonce": nonce, "X-Signature": signature, **(VERSIONS if path == "/status" else {})})

    def status(self, **options):
        return self.call("GET", "/status", **options)

    def series_library(self):
        """Osobna biblioteka seriali. Jej ID wynika z biblioteki filmów, więc nie trzeba go zapisywać."""
        return str(uuid.uuid5(uuid.UUID(self.library_id), "seriale"))

    def rotate(self):
        """Prosi o nowy sekret i od razu potwierdza go pierwszym użyciem."""
        status, reply = self.call("POST", "/secret/rotate")
        if status != 200:
            return status, reply
        old, self.secret = self.secret, reply["secret"]
        status, reply = self.status()
        if status != 200:
            self.secret = old
        return status, reply


    def accepted(self, method, path, body):
        """Wysyła zadanie i zwraca jego jobId. Chwilowe błędy ponawia z tą samą treścią."""
        data = json.dumps(body).encode()
        for attempt in range(6):
            try:
                status, reply = self.call(method, path, data)
            except OSError as error:
                status, reply = 0, str(error)
            if status == 202:
                return reply["jobId"]
            if status not in (0, 429) and status < 500:
                break
            time.sleep(2 ** attempt / 2)
        raise RuntimeError(f"{method} {path}: {status} {reply}")

    def next_revision(self):
        self.revision += 1
        return self.revision

    def send_full(self, items, libraries=(), partial=False):
        """Wysyła listę bibliotek i pełny przebieg. Dodatkowe biblioteki to pary (ID, nazwa). partial oznacza, że części bibliotek nie dało się odczytać.
        Zwraca identyfikatory wszystkich zadań."""
        self.revision = max(self.revision, self.status()[1]["lastRevision"])
        jobs = [self.accepted("PUT", "/libraries", {
            "revision": self.next_revision(), "libraries": [
                {"libraryId": key, "name": name} for key, name in ((self.library_id, "Filmy"), *libraries)]})]
        run = str(uuid.uuid4())
        jobs.append(self.accepted("POST", "/sync/runs", {"runId": run, "revision": self.next_revision()}))
        batches = [items[start:start + 200] for start in range(0, len(items), 200)]
        for number, batch in enumerate(batches):
            jobs.append(self.accepted("POST", f"/sync/runs/{run}/batches", {"sequence": number, "items": [checked(item) for item in batch]}))
        jobs.append(self.accepted("POST", f"/sync/runs/{run}/complete", {
            "batchCount": len(batches), "itemCount": len(items), **({"partial": True} if partial else {})}))
        return jobs

    def send_changes(self, upserts=(), removed=()):
        """Wysyła zmiany przyrostowe. Zwraca identyfikator zadania."""
        self.revision = max(self.revision, self.status()[1]["lastRevision"])
        return self.accepted("POST", "/sync/changes", {
            "changeId": str(uuid.uuid4()), "revision": self.next_revision(),
            "upserts": [checked(item) for item in upserts], "removedCopyIds": list(removed)})

    def send_refresh(self, items):
        """Odpowiada na refreshCopies: wysyła wskazane kopie jeszcze raz, a nieznane zgłasza jako usunięte."""
        wanted = self.status()[1]["refreshCopies"]
        known = {item["copyId"]: item for item in items}
        jobs = [self.send_changes([known[key] for key in wanted if key in known], [key for key in wanted if key not in known])] if wanted else []
        return len(wanted), jobs

    def compare(self, items, partial=False):
        """Porównuje listę z portalem. Zwraca pozycje do wysłania i copyId, których serwer już nie ma."""
        body = {"revision": self.next_revision(), "count": len(items), "total": total(items), "partial": partial}
        status, reply = self.post("/sync/compare", body)
        if status != 200:
            sys.exit(f"Porównanie: {status} {reply}")
        if reply["same"]:
            return [], []
        own = [total(item for item in items if item["copyId"].startswith(f"{group:02x}")) for group in range(256)]
        wrong = [f"{group:02x}" for group in range(256) if own[group] != reply["groups"][group]]
        rows = {}
        for start in range(0, len(wrong), 32):
            answer = self.post("/sync/compare/items", {"revision": body["revision"], "groups": wrong[start:start + 32]})[1]
            rows |= {row["copyId"]: row["check"] for row in answer["items"]}
        known = {item["copyId"] for item in items}
        return ([item for item in items if item["copyId"][:2] in wrong and rows.get(item["copyId"]) != checked(item)["check"]],
                [copy for copy in rows if copy not in known])

    def post(self, path, body):
        """Zwykłe żądanie z odpowiedzią od razu, bez zadania."""
        return self.call("POST", path, json.dumps(body).encode())

    def link_code(self):
        """Zwraca (linkId, kod do wpisania w portalu)."""
        status, reply = self.post("/links/codes", {})
        if status != 201:
            raise RuntimeError(f"Kod: {status} {reply}")
        return reply["linkId"], reply["code"]

    def send_links(self, kind, link, items, revision):
        """Wysyła historię (history) albo ulubione (favorites) partiami po 1000. Zwraca sumę przyjętych."""
        applied = 0
        for start in range(0, len(items), 1000):
            status, reply = self.post(f"/links/{link}/{kind}", {"revision": revision + start // 1000, "items": items[start:start + 1000]})
            if status != 200:
                raise RuntimeError(f"{kind}: {status} {reply}")
            applied += reply["applied"]
        return applied

    def favorite_requests(self, wait=45):
        """Czeka na prośby o ulubione tak jak plugin."""
        return self.call("GET", f"/favorites/requests?wait={wait}")[1]["requests"]

    def send_covers(self):
        """Wysyła okładki, o które prosi portal. Zwraca liczbę przyjętych."""
        sent = 0
        while wanted := [sha for sha in self.status()[1]["missingCovers"] if sha in COVERS]:
            for sha in wanted:
                status, reply = self.call("PUT", f"/covers/{sha}", COVERS[sha])
                if status != 204:
                    raise RuntimeError(f"Okładka: {status} {reply}")
                sent += 1
        return sent

    def wait(self, jobs, timeout=300):
        """Czeka na ostatnie zadanie i zwraca wyniki wszystkich."""
        deadline = time.monotonic() + timeout
        while self.call("GET", f"/sync/jobs/{jobs[-1]}")[1]["status"] not in ("done", "failed"):
            if time.monotonic() > deadline:
                raise TimeoutError("Portal nie przetworzył zadań na czas")
            time.sleep(0.2)
        return [self.call("GET", f"/sync/jobs/{job}")[1] for job in jobs]


COVERS = {}


def cover(number):
    """Jednobarwny PNG 400x600 w kolorze zależnym od numeru. Zwraca jego skrót."""
    color = bytes((60 + number * 37 % 160, 60 + number * 59 % 160, 60 + number // 160 * 7 % 160))
    chunk = lambda kind, data: struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    data = (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 400, 600, 8, 2, 0, 0, 0))
            + chunk(b"tEXt", f"numer\0{number}".encode()) + chunk(b"IDAT", zlib.compress((b"\0" + color * 400) * 600)) + chunk(b"IEND", b""))
    sha = hashlib.sha256(data).hexdigest()
    COVERS[sha] = data
    return sha


def extended(number, fields):
    """Pola rozszerzone, ale tylko te, które portal włączył."""
    values = {
        "descriptions": {"overview": f"Wymyślony opis filmu numer {number + 1}."},
        "genres": {"genres": [("Dramat", "Komedia", "Thriller")[number % 3]]}, "countries": {"countries": ["Poland"]},
        "people": {"people": [{"name": f"Reżyser {number % 50}", "role": "director", "character": None},
                              {"name": f"Aktor {number % 200}", "role": "actor", "character": "Główna rola"}]},
        "runtime": {"runtimeMinutes": 80 + number % 80}, "ageRating": {"ageRating": "PL-12"},
        "ratings": {"communityRating": 5 + number % 50 / 10}}
    return {key: value for field in fields for key, value in values[field].items()} or None


def file(minutes, megabits, frames=24):
    """Dane o pliku takie, jakie plugin czyta z Jellyfina. Rozmiar wynika z długości i przepływności."""
    return {"sizeBytes": int(minutes * 60 * megabits * 125_000), "durationSeconds": int(minutes * 60), "bitrate": int(megabits * 1_000_000), "container": "mkv",
            "videoBitrate": int(megabits * 900_000), "frameRate": frames, "bitDepth": 8, "hasVideo": True}


def movies(plugin, count, without_id=0, language="pl", covers=0, fields=()):
    """Wymyślone filmy. Te same numery dają te same ID, więc dwie atrapy mają wspólne filmy."""
    words = ("Nocny", "Ostatni", "Cichy", "Złoty", "Daleki", "Żelazny"), ("pociąg", "brzeg", "ogród", "świt", "list", "most")
    items = []
    for number in range(count + without_id):
        known = number < count
        items.append({
            "copyId": hashlib.sha256(f"{plugin.instance_id}:{number}".encode()).hexdigest(),
            "libraryId": plugin.library_id, "type": "movie",
            "title": f"{words[0][number % 6]} {words[1][number // 6 % 6]} {number + 1}" if known else f"Plik.Bez.Metadanych.{number}",
            "originalTitle": f"Movie {number + 1}" if known else None, "metadataLanguage": language,
            "year": 1950 + number % 76,
            "providerIds": {"imdb": f"tt9{number:07}", "tmdb": str(90000000 + number), "tvdb": None} if known else {},
            "coverSha256": cover(number) if number < min(covers, count) else None,
            "extended": extended(number, fields),
            "technical": {
                "width": 3840 if number % 4 == 0 else 1920, "height": 2160 if number % 4 == 0 else 1080,
                "videoRange": "HDR10" if number % 4 == 0 else "SDR", "videoCodec": "hevc" if number % 2 else "h264",
                "audio": [{"language": "pol", "codec": "eac3", "channels": 6}, {"language": "eng", "codec": "aac", "channels": 2}],
                "subtitles": [{"language": "pol", "codec": "subrip"}], "edition": None, "file": file(80 + number % 80 + number / 100, 20 if number % 4 == 0 else 6)},
        })
    return items


def series(plugin, count, seasons=2, episodes=20, without_id=0, covers=0, fields=(), hard=True):
    """Wymyślone seriale, każdy przed swoimi odcinkami. Pierwszy zbiera trudne przypadki z prawdziwego Jellyfina, a drugi jest w dwóch folderach."""
    library = plugin.series_library()
    key = lambda text: hashlib.sha256(f"{plugin.instance_id}:serial:{text}".encode()).hexdigest()
    items = []

    def episode(parent, name, season, number, end=None, date=None, title=None, uhd=False):
        items.append({
            "copyId": key(f"{parent}:{name}"), "libraryId": library, "type": "episode", "seriesCopyId": key(parent),
            "seasonNumber": season, "episodeNumber": number, "episodeNumberEnd": end, "airDate": date, "title": title,
            "providerIds": {}, "extended": {"runtimeMinutes": 40 + (number or 0) % 20} if "runtime" in fields else None,
            "technical": {
                "width": 3840 if uhd else 1920, "height": 2160 if uhd else 1080, "videoRange": "HDR10" if uhd else "SDR", "videoCodec": "hevc" if uhd else "h264",
                "audio": [{"language": "pol", "codec": "eac3", "channels": 6}, {"language": "eng", "codec": "aac", "channels": 2}],
                "subtitles": [{"language": "pol", "codec": "subrip"}], "edition": None, "file": file(40 + (number or 0) % 20 + len(items) / 1000, 20 if uhd else 5)}})

    for number in range(count + without_id):
        known = number < count
        for folder in ("", ":b") if hard and number == 1 and known else ("",):
            parent = f"{number}{folder}"
            items.append({
                "copyId": key(parent), "libraryId": library, "type": "series",
                "title": f"Serial próbny {number + 1}" if known else f"Folder.Bez.Metadanych.{number}", "originalTitle": f"Series {number + 1}" if known else None,
                "metadataLanguage": "pl", "year": 1990 + number % 36, "endYear": 1990 + number % 36 + seasons,
                "status": (None, "ended", "continuing", "ended")[number % 4], "displayOrder": "dvd" if number % 50 == 3 else None,
                # Te same numery co filmy, bo TMDB numeruje filmy i seriale osobno.
                "providerIds": {"tmdb": str(90000000 + number), "tvdb": str(80000000 + number)} if known else {},
                "coverSha256": cover(100_000 + number) if number < min(covers, count) else None,
                "extended": {name: value for name, value in (extended(number, fields) or {}).items() if name != "runtimeMinutes"} or None})
            for season in range(1, seasons + 1):
                # Drugi folder ma dalsze sezony.
                shown = season + (seasons if folder else 0)
                for n in range(1, episodes + 1):
                    episode(parent, f"{shown}x{n}", shown, n, date=f"{2000 + shown % 20}-{n % 12 + 1:02}-{n % 28 + 1:02}", title=f"Odcinek {shown}-{n}", uhd=number % 5 == 0)
        if hard and number == 0 and known:
            episode("0", "kilka", 1, episodes + 1, end=episodes + 3, title="Pierwszy / Drugi / Trzeci")
            episode("0", "wersja", 1, 1)
            episode("0", "specjalny", 0, 1, title="Za kulisami")
            episode("0", "data", None, None, date="2021-03-05", title="Wydanie z 5 marca")
            episode("0", "rok", 2021, None, date="2021-03-06")
            episode("0", "bezwzgledny", None, 125)
            episode("0", "bez numeru 1", None, None)
            episode("0", "bez numeru 2", None, None)
    return items


def check_security(plugin):
    """Zwraca listę (opis, czy portal zachował się poprawnie)."""
    nonce = secrets.token_hex(16)
    stranger = Plugin(plugin.url, plugin.instance_id, base64.b64encode(bytes(32)).decode())

    def code(result):
        return result[0], ((result[1] or {}).get("error") or {}).get("code")

    return [
        ("poprawny podpis przyjęty", code(plugin.status(nonce=nonce)) == (200, None)),
        ("powtórzony nonce odrzucony", code(plugin.status(nonce=nonce)) == (401, "replayed_nonce")),
        ("zły sekret odrzucony", code(stranger.status()) == (401, "invalid_signature")),
        ("podpis innej ścieżki odrzucony", code(plugin.status(signed_path="/inna")) == (401, "invalid_signature")),
        ("stary czas odrzucony", code(plugin.status(offset=-400)) == (401, "invalid_timestamp")),
        ("zakodowana ścieżka przyjęta", code(plugin.call("GET", "/%73tatus?a=%2F&b=%41")) == (200, None)),
    ]


def save(path, plugin):
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(os.open(path, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600), "w") as file:
        json.dump(vars(plugin), file)


def main():
    parser = argparse.ArgumentParser(description="Atrapa pluginu Jellyfin")
    parser.add_argument("--stan", type=Path, default=Path(__file__).parent.parent / "secrets/atrapa.json")
    commands = parser.add_subparsers(dest="command", required=True)
    register = commands.add_parser("rejestruj", help="podłącz do portalu")
    register.add_argument("adres")
    register.add_argument("kod")
    register.add_argument("--nazwa", default="Atrapa")
    commands.add_parser("status", help="odczytaj stan")
    commands.add_parser("rotuj", help="wymień sekret")
    commands.add_parser("sprawdz", help="sprawdź, czy portal odrzuca złe żądania")
    sync = commands.add_parser("importuj", help="wyślij pełną listę wymyślonych filmów i seriali")
    sync.add_argument("--filmow", type=int, default=50)
    sync.add_argument("--bez-id", type=int, default=3, help="ile dodatkowych filmów bez ID trafi do moderacji")
    sync.add_argument("--seriali", type=int, default=0, help="ile seriali, pierwszy zbiera trudne przypadki")
    sync.add_argument("--odcinkow", type=int, default=20, help="ile odcinków ma każdy z dwóch sezonów")
    sync.add_argument("--niepelny", action="store_true", help="zgłoś, że części bibliotek nie dało się odczytać")
    sync.add_argument("--okladek", type=int, default=20, help="ile pierwszych filmów i seriali ma okładkę")
    link = commands.add_parser("polacz", help="pokaż kod do połączenia konta i wyślij wymyśloną historię")
    link.add_argument("--obejrzanych", type=int, default=20, help="ile pierwszych filmów z importu jest obejrzanych")
    commands.add_parser("ulubione", help="odbieraj z portalu prośby o ulubione i potwierdzaj je, aż do Ctrl+C")
    options = parser.parse_args()

    if options.command == "rejestruj":
        status, reply, plugin = Plugin.register(options.adres, options.kod, options.nazwa)
        if plugin:
            save(options.stan, plugin)
            reply = {"instanceId": plugin.instance_id, "status": reply["status"]}
        ok = plugin is not None
    else:
        if not options.stan.exists():
            sys.exit("Najpierw użyj polecenia: rejestruj")
        plugin = Plugin(**json.loads(options.stan.read_text()))
        if options.command == "sprawdz":
            results = check_security(plugin)
            for text, passed in results:
                print("OK:  " if passed else "BŁĄD:", text)
            sys.exit(not all(passed for _, passed in results))
        if options.command == "importuj":
            started = time.monotonic()
            state = plugin.status()[1]
            items = movies(plugin, options.filmow, options.bez_id, covers=options.okladek, fields=state["fields"])
            libraries = []
            # Tak samo postępuje prawdziwy plugin: bez obu typów na liście wysyła same filmy.
            if options.seriali and {"series", "episode"} <= set(state.get("itemTypes", ())):
                items += series(plugin, options.seriali, episodes=options.odcinkow, covers=options.okladek, fields=state["fields"])
                libraries = [(plugin.series_library(), "Seriale")]
            jobs = plugin.send_full(items, libraries, partial=options.niepelny)
            save(options.stan, plugin)
            sent = time.monotonic() - started
            results = plugin.wait(jobs)
            print(f"Wysłano w {sent:.1f} s, przetworzono po {time.monotonic() - started:.1f} s od startu.")
            for field, text in (("applied", "zapisane"), ("pending", "do moderacji"), ("waitingForSeries", "czekają na serial"), ("removed", "usunięte")):
                print(f"{text}: {sum(job['counts'][field] for job in results[2:])}")
            print(f"wysłane okładki: {plugin.send_covers()}")
            failed = [job for job in results if job["status"] != "done"]
            sys.exit(f"Nieudane zadania: {failed}" if failed else 0)
        if options.command == "polacz":
            link_id, code = plugin.link_code()
            print(f"Wpisz ten kod w portalu, na stronie swojego konta: {code}", flush=True)
            while (state := plugin.call("GET", f"/links/{link_id}")[1]["state"]) == "waiting":
                time.sleep(3)
            if state != "active":
                sys.exit("Kod wygasł.")
            items = [{"copyId": item["copyId"], "watched": True, "watchedAt": time.strftime("%Y-%m-%dT20:00:00Z", time.gmtime(time.time() - 86400 * (number + 1))), "dateKind": "played"}
                     for number, item in enumerate(movies(plugin, options.obejrzanych))]
            print(f"Połączono. Przyjęte pozycje historii: {plugin.send_links('history', link_id, items, 1)}")
            sys.exit()
        if options.command == "ulubione":
            while True:
                wishes = plugin.favorite_requests()
                for wish in wishes:
                    print("Prośba o", "dodanie" if wish["favorite"] else "usunięcie", flush=True)
                if wishes:
                    plugin.post("/favorites/results", {"results": [{"requestId": wish["requestId"], "result": "done"} for wish in wishes]})
        status, reply = plugin.rotate() if options.command == "rotuj" else plugin.status()
        save(options.stan, plugin)
        ok = status == 200

    print(status, json.dumps(reply, ensure_ascii=False, indent=2))
    sys.exit(not ok)


if __name__ == "__main__":
    main()
