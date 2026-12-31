"""Scenariusz całego portalu przez nginx, dwie repliki API i dwa workery. Uruchamia go smoke.sh."""
import base64
import hmac
import json
import os
import re
import struct
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import zlib
from pathlib import Path

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).parent.parent / "tools"))
from atrapa_pluginu import Plugin, check_security, movies, series  # noqa: E402

url, phase, state = sys.argv[1], sys.argv[2], Path(sys.argv[3])
secret_dir = Path(os.environ["FILMODEX_SECRETS_DIR"])


class Browser:
    cookie = csrf = ""

    def call(self, method, path, body=None, headers=None):
        request = urllib.request.Request(url + path, method=method, headers=headers or {},
                                         data=None if body is None else json.dumps(body).encode())
        request.add_header("Content-Type", "application/json")
        request.add_header("Cookie", self.cookie)
        request.add_header("X-CSRF-Token", self.csrf)
        try:
            response = urllib.request.urlopen(request, timeout=20)
        except urllib.error.HTTPError as error:
            response = error
        jar = dict(item.split("=", 1) for item in self.cookie.split("; ") if item)
        jar.update(header.split(";")[0].split("=", 1) for header in response.headers.get_all("Set-Cookie") or [])
        self.cookie = "; ".join(f"{name}={value}" for name, value in jar.items() if value)
        text = response.read()
        data = json.loads(text) if text else {}
        if isinstance(data, dict):
            self.csrf = data.get("csrfToken") or self.csrf
        return response.status, data


def totp(secret, step):
    digest = hmac.digest(base64.b32decode(secret), step.to_bytes(8), "sha1")
    offset = digest[-1] & 15
    return f"{(int.from_bytes(digest[offset:offset + 4]) & 0x7FFFFFFF) % 1_000_000:06}"


def check(text, condition):
    if not condition:
        sys.exit("BŁĄD: " + text)
    print("OK:", text)


if phase == "start":
    admin = Browser()
    login, password = (secret_dir / "test_admin").read_text().split("\n")[:2]
    code = (secret_dir / "setup_code").read_text()
    account = {"code": code, "email": "smoke@example.test", "password": "haslo do smoke testu"}
    check("zły kod startowy odrzucony", admin.call("POST", "/api/setup", {**account, "code": "x"})[0] == 403)
    check("pierwszy administrator utworzony", admin.call("POST", "/api/setup", account)[0] == 200)
    check("drugi raz się nie da", Browser().call("POST", "/api/setup", account)[0] == 409)
    test = Browser()
    check("testowy administrator włączony", test.call("POST", "/api/session", {"email": login, "password": password})[0] == 200)

    code = admin.call("POST", "/api/admin/registration-codes", {})[1]["code"]
    status, reply, plugin = Plugin.register(url, code)
    check("atrapa zarejestrowana, czeka na zgodę", status == 201 and reply["status"] == "pending")
    check("kod działa tylko raz", Plugin.register(url, code)[0] == 422)
    check("przed zgodą rotacja zabroniona", plugin.rotate()[0] == 403)
    path = f"/api/admin/instances/{plugin.instance_id}/status"
    check("instancja zatwierdzona", admin.call("POST", path, {"status": "active"})[0] == 204)
    for text, passed in check_security(plugin):
        check(text, passed)
    old = Plugin(url, plugin.instance_id, plugin.secret)
    check("rotacja sekretu", plugin.rotate()[0] == 200 and old.status()[0] == 401)

    # nginx nadpisuje nagłówek, więc zmyślony adres nie omija limitu.
    statuses = [Browser().call("POST", "/api/session", {"email": "nikt", "password": "x"},
                               {"X-Forwarded-For": f"198.51.100.{number}"})[0] for number in range(6)]
    check("limit logowania mimo fałszywego adresu", statuses == [401] * 5 + [429])

    _, _, second = Plugin.register(url, admin.call("POST", "/api/admin/registration-codes", {})[1]["code"], "Druga")
    admin.call("POST", f"/api/admin/instances/{second.instance_id}/status", {"status": "active"})
    # Bez czekania na wynik: smoke.sh zabija teraz jeden worker w trakcie importu.
    jobs = [server.send_full(movies(server, 2000, 5)) for server in (plugin, second)]
    print("OK: dwa serwery wysłały po 2005 pozycji, wspólne filmy")
    state.write_text(json.dumps([admin.cookie, admin.csrf, test.cookie, vars(plugin), vars(second), jobs]))
    sys.exit()

cookie, csrf, test_cookie, first_state, second_state, jobs = json.loads(state.read_text())
admin, test = Browser(), Browser()
admin.cookie, admin.csrf, test.cookie = cookie, csrf, test_cookie
plugin, second = Plugin(**first_state), Plugin(**second_state)
plugin.url = second.url = url  # Po restarcie Docker wybiera inny port.
if phase == "import":
    started = time.monotonic()
    for server, ids in zip((plugin, second), jobs):
        results = server.wait(ids, 90)
        check("import dokończony mimo zabitego workera", all(job["status"] == "done" for job in results)
              and sum(job["counts"]["applied"] for job in results[2:]) == 2005)
    listing = admin.call("GET", "/api/movies?lang=pl")[1]
    check("wspólne filmy są w katalogu raz", listing["total"] == 2000)
    check("filmów bez ID nie ma w katalogu, a administrator widzi ich liczbę",
          [row["pendingCount"] for row in admin.call("GET", "/api/admin/instances")[1]] == [5, 5])
    check("bez przypisania brak dostępności", admin.call("GET", "/api/movies?available=true")[1]["total"] == 0)
    users = admin.call("GET", f"/api/admin/instances/{plugin.instance_id}/users")[1]
    me = next(user["userId"] for user in users if user["email"] == "smoke@example.test")
    check("przypisanie do serwera", admin.call("PUT", f"/api/admin/instances/{plugin.instance_id}/users/{me}")[0] == 204)
    movie = admin.call("GET", "/api/movies?available=true")[1]["movies"][0]
    servers = admin.call("GET", f"/api/movies/{movie['mediaId']}")[1]["servers"]
    check("widać tylko przypisany serwer", movie["serverCount"] == 1 and [row["name"] for row in servers] == ["Atrapa"])
    fields = ["descriptions", "genres", "countries", "people"]
    check("zakres importu", admin.call("PUT", "/api/admin/import-settings", {"fields": fields})[0] == 204
          and plugin.status()[1]["fields"] == fields)
    results = plugin.wait(plugin.send_full(movies(plugin, 10, covers=10, fields=fields)))
    check("kolejny przebieg usuwa brakujące kopie", results[-1]["counts"]["removed"] == 1995)
    check("filmy zostają w katalogu", admin.call("GET", "/api/movies")[1]["total"] == 2000
          and admin.call("GET", "/api/movies?available=true")[1]["total"] == 10)
    check("okładki wysłane i już niepotrzebne", plugin.send_covers() == 10 and plugin.status()[1]["missingCovers"] == [])
    movie = admin.call("GET", "/api/movies?available=true")[1]["movies"][0]
    details = admin.call("GET", f"/api/movies/{movie['mediaId']}?lang=pl")[1]
    check("opis i gatunki w katalogu", details["overview"].startswith("Wymyślony opis") and len(details["genres"]) == 1)
    for cookie, expected in ((admin.cookie, 200), (None, 401)):
        request = urllib.request.Request(url + details["coverUrl"], headers={"Cookie": cookie} if cookie else {})
        try:
            with urllib.request.urlopen(request, timeout=20) as reply:
                status = reply.status if reply.read(4) == b"RIFF" else 0
        except urllib.error.HTTPError as error:
            status = error.code
        check("okładka dla zalogowanego" if cookie else "okładka ukryta bez logowania", status == expected)
    check("filtr kraju i lista krajów", admin.call("GET", "/api/movies?country=PL")[1]["total"] == 10
          and admin.call("GET", "/api/movies/filters")[1]["countries"] == [{"code": "PL", "count": 10}])
    check("zła wartość filtra daje zrozumiały błąd", [admin.call("GET", f"/api/movies{path}?resolution=8K")[1]["error"]["code"] for path in ("", "/filters")] == ["invalid_filter"] * 2)
    check("podpowiedzi znajdują osobę", admin.call("GET", "/api/movies/suggest?lang=pl&q=re%C5%BCyser")[1]["movies"][0]["person"].startswith("Reżyser"))
    overview = admin.call("GET", f"/api/admin/instances/{plugin.instance_id}/libraries")[1]
    check("biblioteka, okładki i wynik synchronizacji", overview["libraries"][0]["numbers"]["types"][0]["titles"] == 10
          and overview["covers"] == {"total": 10, "ready": 10, "rejected": 0} and overview["lastSync"]["received"] == 10)
    media = movie["mediaId"]
    ask = [admin.call("POST", "/api/admin/refresh", {"mediaIds": [media]})[1] for _ in range(2)]
    count, answer = plugin.send_refresh(movies(plugin, 10, covers=10, fields=fields))
    plugin.wait(answer)
    states = {row["name"]: row["state"] for row in admin.call("GET", f"/api/admin/refresh/{media}")[1]["servers"]}
    check("ręczne odświeżenie z serwera", [len(row["servers"]) for row in ask] == [2, 2] and count == 1
          and states == {"Atrapa": "done", "Druga": "waiting"} and plugin.status()[1]["refreshCopies"] == [])
    gone = movies(plugin, 1)[0]["copyId"]
    check("zmiana usuwa kopię", plugin.wait([plugin.send_changes(removed=[gone])])[0]["counts"]["removed"] == 1
          and admin.call("GET", "/api/movies?available=true")[1]["total"] == 9)
    plugin.wait([plugin.send_changes(upserts=movies(plugin, 1))])
    # Seriale mają te same numery TMDB co filmy. Katalog filmów ma się przez nie nie zmienić.
    results = plugin.wait(plugin.send_full(movies(plugin, 10, covers=10, fields=fields) + series(plugin, 3, episodes=5, without_id=1, fields=fields), [(plugin.series_library(), "Seriale")]))
    counts = [sum(job["counts"][name] for job in results[2:-1]) for name in ("applied", "pending", "waitingForSeries")]
    check("seriale i odcinki zaimportowane, serial bez ID czeka na moderację", counts == [73, 1, 0])
    kinds = {row["type"]: (row["titles"], row["files"]) for row in admin.call("GET", f"/api/admin/instances/{plugin.instance_id}/libraries")[1]["total"]["types"]}
    check("seriale liczone osobno od filmów", kinds == {"movie": (10, 10), "series": (3, 48)})
    check("seriale nie mieszają się z filmami", admin.call("GET", "/api/movies?available=true")[1]["total"] == 10)
    shows = admin.call("GET", "/api/movies?lang=pl&type=series&available=true")[1]
    show = admin.call("GET", f"/api/movies/{shows['movies'][0]['mediaId']}?lang=pl")[1]
    check("strona serialu ma sezony i odcinki", shows["total"] == 3 and show["type"] == "series" and show["seasons"][0]["number"] == 1
          and show["seasons"][0]["episodes"][0]["copies"] != [])
    filters = "type=all&available=true&genre=drama&genre=comedy&noCountry=DE"
    options = admin.call("GET", f"/api/movies/filters?types=true&{filters}")[1]
    check("liczniki zgadzają się z listą", all(admin.call("GET", f"/api/movies?{filters.replace('type=all', 'type=' + kind)}")[1]["total"] == count for kind, count in options["types"].items())
          and all(admin.call("GET", f"/api/movies?{filters}&resolution={row['value']}")[1]["total"] == row["count"] for row in options["resolutions"]))
    results = plugin.wait(plugin.send_full(movies(plugin, 10, covers=10, fields=fields)))
    check("odznaczona biblioteka seriali zabiera je razem z odcinkami", results[0]["counts"]["removed"] == 63)
    check("zmiana przywraca kopię", admin.call("GET", "/api/movies?available=true")[1]["total"] == 10)
    queue = admin.call("GET", "/api/admin/moderation")[1]
    item = next(row["item"] for row in queue["groups"] if row["item"]["instanceId"] == second.instance_id)
    status, reply = admin.call("POST", "/api/admin/moderation/decisions", {
        "instanceId": item["instanceId"], "key": item["key"], "action": "create", "title": "Film z moderacji", "language": "pl"})
    check("decyzja moderatora tworzy film", queue["total"] == 5 and status == 200)
    second.wait(second.send_full(movies(second, 2000, 5)))
    check("kolejny import nie pyta drugi raz", admin.call("GET", "/api/admin/moderation")[1]["total"] == 4)
    media = reply["mediaId"]
    changes = {"changes": [{"field": "title", "language": "pl", "value": "Poprawiony tytuł"}]}
    check("ręczna zmiana tytułu", admin.call("POST", f"/api/admin/movies/{media}/changes", changes)[0] == 204
          and admin.call("GET", f"/api/movies/{media}?lang=pl")[1]["title"] == "Poprawiony tytuł")
    entry = admin.call("GET", f"/api/admin/history?mediaId={media}")[1]["entries"][0]
    check("cofnięcie zmiany", admin.call("POST", f"/api/admin/history/{entry['historyId']}/undo", {})[0] == 204
          and admin.call("GET", f"/api/movies/{media}?lang=pl")[1]["title"] == "Film z moderacji")
    found = admin.call("GET", "/api/movies?lang=pl&q=FILM%20z%20modercaji")[1]["movies"]
    check("wyszukiwanie z literówką", [row["mediaId"] for row in found] == [media])
    first = admin.call("GET", "/api/movies?available=true&audio=eng&resolution=4K&lang=pl")[1]
    check("filtry jakości i języka", 0 < first["total"] < 10)
    saved = first["movies"][0]["mediaId"]
    check("film na liście", admin.call("PUT", "/api/watchlist", {"mediaId": saved, "saved": True})[0] == 204
          and [row["mediaId"] for row in admin.call("GET", "/api/watchlist")[1]["movies"]] == [saved])
    read = admin.call("GET", "/api/movies/phrase?q=horror%204k%20po%20polsku%20fraza-ze-smoke")[1]
    check("fraza zamieniona na filtry", read["filters"] == {"genre": ["horror"], "language": ["pol"], "resolution": ["4K"]} and read["text"] == "fraza-ze-smoke")
    check("wyszukiwanie zapisane", admin.call("POST", "/api/searches", {"query": "genre=horror", "phrase": "horror", "name": "Moje"})[0] == 204)
    check("inne konto nie widzi wyszukiwań", test.call("GET", "/api/searches")[1] == {"saved": [], "recent": []})
    check("inne konto nie widzi listy", test.call("GET", "/api/watchlist")[1]["total"] == 0)
    def script(browser):
        """Skórka, którą strona ustawi przed pierwszym rysowaniem."""
        with urllib.request.urlopen(urllib.request.Request(url + "/api/skin.js", headers={"Cookie": browser.cookie})) as response:
            return response.read().decode().split("'")[1]

    check("skórka przed logowaniem jest domyślna", script(Browser()) == "cinema")
    check("własna skórka zapisana przy koncie", admin.call("PUT", "/api/account/skin", {"skin": "poster"})[0] == 204 and script(admin) == "poster")
    check("domyślna skórka zmieniona", admin.call("PUT", "/api/admin/skin", {"skin": "archive"})[0] == 204
          and script(Browser()) == "archive" and script(admin) == "poster")
    # Łączenie kont, historia, ulubione i oceny.
    shows = plugin.wait(plugin.send_full(movies(plugin, 10, covers=10, fields=fields) + series(plugin, 1, seasons=1, episodes=4, hard=False), [(plugin.series_library(), "Seriale")]))
    link, code = plugin.link_code()
    path = "/api/account/links"
    test.call("GET", "/api/session")  # Odświeża znacznik CSRF.
    check("obce konto nie użyje kodu", test.call("POST", path, {"code": code})[1]["error"]["code"] == "invalid_link_code")
    check("kod pokazuje nazwę serwera", admin.call("POST", f"{path}/check", {"code": code.lower()})[1]["name"] == "Atrapa" and plugin.call("GET", f"/links/{link}")[1]["state"] == "waiting")
    check("konto połączone", admin.call("POST", path, {"code": code})[0] == 204 and plugin.call("GET", f"/links/{link}")[1]["state"] == "active")
    status = plugin.status()[1]
    check("plugin widzi powiązanie w statusie", status["history"]["links"] == status["favorites"]["links"] == [{"linkId": link, "lastRevision": 0}])
    copies = [item["copyId"] for item in movies(plugin, 3)]
    episodes = [item["copyId"] for item in series(plugin, 1, seasons=1, episodes=4, hard=False) if item["type"] == "episode"]
    watched = [{"copyId": copy, "watched": True, "watchedAt": "2026-05-01T20:15:00Z", "dateKind": "played"} for copy in copies[:2] + episodes[:3]]
    check("historia przyjęta, a ponowienie pominięte", [plugin.send_links("history", link, watched + [{"copyId": copies[2], "progressPercent": 40, "progressAt": "2026-05-02T19:00:00Z"}], 1) for _ in range(2)] == [6, 0])
    mine = {(row["movie"]["type"], row["history"]["watched"], row["history"]["percent"], row["history"]["episodes"], row["history"]["total"]) for row in admin.call("GET", "/api/history")[1]["entries"]}
    check("moja historia ma filmy i postęp serialu", mine == {("movie", True, None, 1, None), ("movie", False, 40, 0, None), ("series", False, None, 3, 4)})
    check("filtr nieobejrzanych", [admin.call("GET", f"/api/movies?available=true&history={kind}")[1]["total"] for kind in ("watched", "unwatched", "progress")] == [2, 8, 1])
    check("inne konto nie widzi historii", test.call("GET", "/api/history")[1]["total"] == 0)
    media = admin.call("GET", "/api/movies?history=watched")[1]["movies"][0]["mediaId"]
    check("inne konto widzi liczbę osób bez nazwy", test.call("GET", f"/api/movies/{media}/mine")[1]["people"] == {"count": 1, "names": [], "ids": []})
    # Czekające żądanie przez nginx: prośba trafia na jedną replikę, a plugin może czekać na drugiej.
    got = []
    waiter = threading.Thread(target=lambda: got.extend(plugin.favorite_requests()))
    waiter.start()
    time.sleep(1)
    started = time.monotonic()
    check("prośba o ulubione przyjęta", admin.call("PUT", "/api/favorites", {"mediaId": media, "instanceId": plugin.instance_id, "favorite": True})[0] == 202)
    waiter.join(10)
    check("plugin dostał prośbę od razu", len(got) == 1 and got[0]["linkId"] == link and time.monotonic() - started < 4)
    plugin.post("/favorites/results", {"results": [{"requestId": got[0]["requestId"], "result": "done"}]})
    check("serce zapisane", [row["mediaId"] for row in admin.call("GET", "/api/movies?favorites=true")[1]["movies"]] == [media])
    started = time.monotonic()
    check("puste czekanie 45 sekund przechodzi przez nginx", plugin.favorite_requests() == [] and 44 < time.monotonic() - started < 50)
    for browser, value in ((admin, 6), (test, 9)):
        browser.call("PUT", "/api/ratings", {"mediaId": media, "value": value})
    row = admin.call("GET", "/api/movies?community=7")[1]["movies"][0]
    check("ocena społeczności", row["mediaId"] == media and row["community"] == {"value": 7.5, "votes": 2})
    plugin.wait(plugin.send_full(movies(plugin, 10, covers=10, fields=fields)))
    check("odznaczona biblioteka nie kasuje historii", admin.call("GET", "/api/history")[1]["total"] == 4)
    (secret_dir / "powiazanie").write_text(json.dumps([link, media]))
    unwanted = next(row["mediaId"] for row in admin.call("GET", "/api/movies?history=unwatched&available=true")[1]["movies"])
    check("nie interesuje mnie", admin.call("PUT", "/api/suggestions/marks", {"mediaId": unwanted, "kind": "no"})[0] == 204)
    picks = admin.call("GET", "/api/suggestions?lang=pl&type=all")[1]
    check("podpowiedzi bez tytułów ukrytych i obejrzanych", picks["state"] in ("new", "few", "ready")
          and not {unwanted, media} & {row["movie"]["mediaId"] for row in picks["here"] + picks["outside"]} and all(row["reason"]["up"] for row in picks["here"]))
    check("inne konto nie widzi ukrytych", test.call("GET", "/api/suggestions/settings")[1]["hidden"] == []
          and [row["mediaId"] for row in admin.call("GET", "/api/suggestions/settings")[1]["hidden"]] == [unwanted])
    home = admin.call("GET", "/api/home?lang=pl")[1]
    check("strona główna odpowiada i zna części", home["hasTitles"] and all(section["items"] for section in home["sections"]))
    code = test.call("POST", "/api/friends/code", {})[1]["code"]
    check("kod od znajomego łączy raz", admin.call("POST", "/api/friends/code/check", {"code": code})[0] == 200 and admin.call("POST", "/api/friends/code/use", {"code": code})[0] == 204
          and admin.call("POST", "/api/friends/code/use", {"code": code})[0] == 422)
    friend = admin.call("GET", "/api/together")[1]["people"]["friends"][0]["personId"]
    group = {"groupId": admin.call("POST", "/api/groups", {"name": "Grupa ze smoke"})[1]["groupId"]}
    check("do grupy wchodzi się dopiero po przyjęciu zaproszenia", admin.call("POST", "/api/groups/invite", {**group, "personId": friend})[0] == 204 and test.call("POST", "/api/groups/read", group)[0] == 404
          and test.call("POST", "/api/groups/answer", {**group, "accept": True})[0] == 204 and test.call("POST", "/api/groups/read", group)[0] == 200)
    pick = {**group, "people": [friend], "lang": "pl", "type": "all"}
    found = admin.call("POST", "/api/together/titles", pick)[1]
    check("bez zgody portal mówi, że nie wie", len(found["unknown"]) == 1)
    check("zgoda na historię tylko w tej grupie", test.call("PUT", "/api/groups/history", {**group, "allowed": True})[0] == 204 and admin.call("POST", "/api/together/titles", pick)[1]["unknown"] == [])
    titles = [row["mediaId"] for row in admin.call("GET", "/api/movies")[1]["movies"][:2]]
    vote = {"voteId": admin.call("POST", "/api/votes", {**group, "people": [friend], "titles": titles, "hours": 1})[1]["voteId"]}
    for browser in (admin, test):
        browser.call("PUT", "/api/votes/ballot", {**vote, "mediaId": titles[1], "choice": "yes"})
        browser.call("PUT", "/api/votes/done", {**vote, "done": True})
    check("głosowanie ma zwycięzcę", test.call("POST", "/api/votes/read", vote)[1]["winner"] == titles[1])
elif phase == "vod":
    check("bez klucza TMDB nie da się włączyć VOD", admin.call("PUT", "/api/admin/vod", {"enabled": True, "country": "PL"})[0] == 409)
    check("klucz TMDB zapisany", admin.call("PUT", "/api/admin/integrations/tmdb", {"value": "klucz-smoke-0123456789"})[0] == 204)
    test = admin.call("POST", "/api/admin/integrations/tmdb/tests", {})[1]["testId"]
    for _ in range(20):
        result = admin.call("GET", f"/api/admin/integrations/tmdb/tests/{test}")[1]["result"]
        if result:
            break
        time.sleep(1)
    check("worker sprawdził klucz TMDB", result == "works")
    check("serwisy VOD włączone", admin.call("PUT", "/api/admin/vod", {"enabled": True, "country": "PL"})[0] == 204)
    for _ in range(40):
        found = admin.call("GET", "/api/movies?vod=true")[1]
        if found["total"]:
            break
        time.sleep(1)
    check("worker sprawdził filmy w tle", found["total"] > 0 and found["movies"][0]["onVod"])
    for _ in range(40):
        card = admin.call("POST", "/api/requests/check?lang=pl", {"link": "https://www.themoviedb.org/movie/909090"})[1]
        if card["title"]["posterUrl"]:
            break
        time.sleep(1)
    check("worker pobrał tytuł i plakat prośby", (card["title"]["title"], card["title"]["year"], card["title"]["waiting"]) == ("Film z atrapy", 2020, False))
    check("ocena pochodzi z TMDB", found["movies"][0]["rating"] == {"value": 7.5, "source": "tmdb", "votes": 321})
    for _ in range(40):
        vod = admin.call("GET", f"/api/movies/{found['movies'][0]['mediaId']}")[1]["vod"]
        logo = vod["offers"][0]["services"][0]["logoUrl"]
        if logo:
            break
        time.sleep(1)
    check("serwis widać przy filmie", vod["offers"] == [{"kind": "flatrate", "services": [{"name": "Serwis z atrapy", "logoUrl": logo, "own": False}]}] and vod["checkedAt"])
    with urllib.request.urlopen(urllib.request.Request(url + logo, headers={"Cookie": admin.cookie}), timeout=20) as reply:
        check("logo serwisu podaje portal", reply.read(4) == b"RIFF")
    # Link do kolekcji jest dopiero wtedy, gdy worker pobierze listę jej części.
    for _ in range(40):
        film = admin.call("GET", f"/api/movies/{found['movies'][0]['mediaId']}?lang=pl")[1]
        if film["collection"]:
            break
        time.sleep(1)
    check("zwiastun jest linkiem do znanego serwisu", film["trailer"] == {"service": "youtube", "url": "https://www.youtube.com/watch?v=zwiastun_01", "language": "pl"})
    check("obsada z TMDB prowadzi do osoby", {row["personId"] for row in film["people"]} == {71} and film["collection"] and film["collection"]["collectionId"] == 70)
    for _ in range(40):
        faces = admin.call("POST", "/api/people/faces", {"personIds": [71]})[1]["faces"]
        if faces:
            break
        time.sleep(1)
    with urllib.request.urlopen(urllib.request.Request(url + faces[0]["faceUrl"], headers={"Cookie": admin.cookie}), timeout=20) as reply:
        check("małe zdjęcie osoby podaje portal", reply.read(4) == b"RIFF")
    age = admin.call("GET", "/api/admin/data-age")[1]
    check("wiek danych ma wartości domyślne, a limit 6 miesięcy jest wyłączony", (age["newHours"], age["openDays"], age["oldDays"]) == (24, 7, 30) and admin.call("GET", "/api/admin/vod")[1]["sixMonths"] is False)
    for _ in range(40):
        person = admin.call("GET", "/api/people/71?lang=pl")[1]
        series = admin.call("GET", "/api/collections/70?lang=pl")[1]
        if person["photoUrl"] and series["ready"]:
            break
        time.sleep(1)
    check("strona osoby uzupełniła się po otwarciu", person["ready"] and person["biography"] == {"text": "Opis osoby z atrapy.", "language": "pl"} and person["titles"])
    with urllib.request.urlopen(urllib.request.Request(url + person["photoUrl"], headers={"Cookie": admin.cookie}), timeout=20) as reply:
        check("zdjęcie osoby podaje portal", reply.read(4) == b"RIFF")
    # Kolejka jest długa, bo właśnie trwa pierwszy import, więc część kolekcji czeka na swoje dane w kwarantannie.
    waits = [part for part in series["parts"] if part["title"] == "Brakująca"]
    check("część kolekcji bez kompletu danych widać tylko z nazwy", series["ready"] and len(waits) == 1 and waits[0]["state"] == "missing" and waits[0]["movie"] is None)
    check("tytułu z kwarantanny nie ma w katalogu", admin.call("GET", "/api/movies?absent=any&origin=collection")[1]["total"] == 0)
    check("administrator widzi, ile tytułów czeka w kwarantannie", admin.call("GET", "/api/admin/tmdb")[1]["hidden"]["total"] == 1)
    for _ in range(40):
        shows = admin.call("GET", "/api/movies?type=series&vod=true&rating=8")[1]
        if shows["total"]:
            break
        time.sleep(1)
    show = admin.call("GET", f"/api/movies/{shows['movies'][0]['mediaId']}")[1]
    check("serial ma ocenę, serwisy i liczbę odcinków z TMDB", show["rating"] == {"value": 8.2, "source": "tmdb", "votes": 99}
          and show["vod"]["offers"][0]["kind"] == "rent" and show["whole"] == {"seasons": 2, "episodes": 16})
    check("bez klucza TVDB nie ma porównania", all(admin.call("GET", f"/api/movies/{row['mediaId']}")[1]["comparison"] is None for row in shows["movies"]))
    check("klucz TVDB zapisany", admin.call("PUT", "/api/admin/integrations/tvdb", {"value": "klucz-tvdb-smoke-0123"})[0] == 204)
    test = admin.call("POST", "/api/admin/integrations/tvdb/tests", {})[1]["testId"]
    for _ in range(40):
        result = admin.call("GET", f"/api/admin/integrations/tvdb/tests/{test}")[1]["result"]
        lists = admin.call("GET", "/api/admin/tvdb")[1]
        if result and lists["enabled"] and lists["titles"]["done"] and not lists["titles"]["waiting"]:
            break
        time.sleep(1)
    check("worker sprawdził klucz TVDB i pobrał listy odcinków", result == "works" and lists["titles"]["done"] == lists["titles"]["total"] > 0)
    check("oceny IMDb włączone", admin.call("PUT", "/api/admin/imdb", {"enabled": True})[0] == 204)
    check("klucz MDBList zapisany", admin.call("PUT", "/api/admin/integrations/mdblist", {"value": "klucz-mdblist-smoke-0123"})[0] == 204)
    for _ in range(90):
        file, usage = admin.call("GET", "/api/admin/imdb")[1], admin.call("GET", "/api/admin/mdblist")[1]
        # Tytuł z atrapy pluginu, bo tylko takie są w atrapie ocen.
        best = admin.call("GET", "/api/movies?type=movie&available=true&by=imdb&byFrom=1&sort=source")[1]["movies"]
        rated = admin.call("GET", f"/api/movies/{best[0]['mediaId']}/ratings")[1] if best else {"ratings": []}
        if file["result"] and len(rated["ratings"]) == 2:
            break
        time.sleep(1)
    check("oceny z pliku IMDb i MDBList są przy tytule, każda raz", file["result"] == "updated" and [(row["source"], row["origin"]) for row in rated["ratings"]] == [("imdb", "imdb"), ("tomatoes", "mdblist")])
    check("limit MDBList zgadza się z usługą, a kolejka jest wyłączona", (usage["accountLimit"], usage["queueLimit"], usage["queueUsed"]) == (1000, 0, 0) and usage["reserveUsed"] > 0)
    top = admin.call("GET", "/api/movies?ranking=true&type=movie&by=imdb")[1]
    check("ranking układa tytuły według ocen", top["total"] == file["titles"] and [row["score"] for row in top["scores"]] == sorted((row["score"] for row in top["scores"]), reverse=True))
elif phase == "accounts":
    mail_url = os.environ["FILMODEX_MAIL_URL"]

    def link_from_mail(address, page):
        for _ in range(60):
            try:
                with urllib.request.urlopen(f"{mail_url}/api/v1/search?query=to:{address}", timeout=5) as reply:
                    messages = json.load(reply)["messages"]
                for message in messages:
                    with urllib.request.urlopen(f"{mail_url}/api/v1/message/{message['ID']}", timeout=5) as reply:
                        found = re.search(rf"/{page}#([0-9a-f]{{64}})", json.load(reply)["Text"])
                    if found:
                        return found[1]
            except OSError:
                pass  # Atrapa jeszcze startuje.
            time.sleep(1)
        sys.exit(f"BŁĄD: wiadomość z linkiem /{page} nie przyszła")

    smtp = {"host": "filmodex-smoke-mail", "port": 1025, "security": "none", "senderAddress": "portal@example.test", "senderName": "Smoke"}
    check("ustawienia poczty", admin.call("PUT", "/api/admin/mail", smtp)[0] == 204)
    email, first_password, new_password = "widz@example.test", "pierwsze haslo widza", "drugie haslo widza"
    status, reply = admin.call("POST", "/api/admin/invitations", {"email": email, "send": True})
    check("zaproszenie wysłane, bez linku na ekranie", status == 200 and reply["link"] is None)
    account = {"token": link_from_mail(email, "join"), "displayName": "Widz", "password": first_password, "terms": 1}
    viewer = Browser()
    check("konto z zaproszenia z poczty", viewer.call("POST", "/api/join", account)[0] == 200)
    check("zaproszenie działa raz", Browser().call("POST", "/api/join", account)[0] == 410)
    check("nowe konto nie ma uprawnień", viewer.call("GET", "/api/admin/moderation")[0] == 403 and viewer.call("GET", "/api/admin/users")[0] == 403)
    person = next(row for row in admin.call("GET", "/api/admin/users")[1] if row["email"] == email)
    roles = {"isMainAdmin": False, "isModerator": True, "instances": [plugin.instance_id]}
    check("nadanie ról", admin.call("PUT", f"/api/admin/users/{person['userId']}/roles", roles)[0] == 204)
    check("moderator nie widzi adresów w historii", "@" not in json.dumps(viewer.call("GET", "/api/admin/history")[1]))
    check("administrator serwera widzi tylko swój", [row["instanceId"] for row in viewer.call("GET", "/api/admin/instances")[1]] == [plugin.instance_id]
          and viewer.call("GET", f"/api/admin/instances/{second.instance_id}/pending")[0] == 404)
    answers = [Browser().call("POST", "/api/password-reset/request", {"email": address}) for address in ("nikt@example.test", email)]
    check("prośba o reset nie zdradza konta", answers[0] == answers[1] and answers[0][0] == 202)
    token = link_from_mail(email, "reset")
    check("nowe hasło z linku", Browser().call("POST", "/api/password-reset", {"token": token, "password": new_password})[0] == 204)
    check("reset zakończył sesję", viewer.call("GET", "/api/session")[1]["user"] is None)
    check("logowanie nowym hasłem", viewer.call("POST", "/api/session", {"email": email, "password": new_password})[0] == 200)

    secret = viewer.call("POST", "/api/account/totp", {})[1]["secret"]
    step = int(time.time()) // 30
    status, reply = viewer.call("POST", "/api/account/totp/confirm", {"code": totp(secret, step)})
    codes = reply.get("recoveryCodes") or []
    check("kody z aplikacji włączone, 10 kodów odzyskiwania", status == 200 and len(codes) == 10)
    stranger = Browser()
    reply = stranger.call("POST", "/api/session", {"email": email, "password": new_password})[1]
    check("samo hasło nie daje sesji", reply == {"secondStep": True} and "session" not in stranger.cookie
          and all(stranger.call("GET", path)[0] == 401 for path in ("/api/movies", "/api/account", "/api/account/security")))
    check("kod użyty przy włączaniu nie działa drugi raz", stranger.call("POST", "/api/session/second-step", {"code": totp(secret, step)})[0] == 422)
    # Kod z następnego okna jest już dozwolony, więc nie trzeba czekać 30 sekund.
    check("drugi krok przez dwie repliki", stranger.call("POST", "/api/session/second-step", {"code": totp(secret, step + 1)})[0] == 200
          and stranger.call("GET", "/api/movies")[0] == 200)
    waiting = Browser()
    waiting.call("POST", "/api/session", {"email": email, "password": new_password})
    (secret_dir / "drugi_krok").write_text(json.dumps([waiting.cookie, codes[0]]))
    # Prośba o tytuł bez klucza TMDB, odpowiedź administratora i powiadomienie.
    admin.call("PUT", f"/api/admin/instances/{plugin.instance_id}/users/{person['userId']}")
    check("cudzy adres odrzucony", viewer.call("POST", "/api/requests/check", {"link": "https://www.themoviedb.org.zly.example/movie/909090"})[1]["error"]["code"] == "invalid_title_link")
    card = viewer.call("POST", "/api/requests/check", {"link": "https://www.themoviedb.org/movie/909090"})[1]
    status, reply = viewer.call("POST", "/api/requests", {"askedId": card["title"]["askedId"], "instanceId": plugin.instance_id})
    check("prośba bez klucza TMDB ma tylko sprawdzony link", status == 200 and card["title"]["status"] == "unverified")
    check("administrator widzi prośbę i nazwę osoby", admin.call("GET", "/api/admin/requests")[1]["requests"][0]["people"] == ["Widz"])
    check("prośba przyjęta", admin.call("PUT", f"/api/admin/requests/{reply['requestId']}", {"state": "accepted"})[0] == 204
          and viewer.call("GET", "/api/notices/summary")[1]["unread"] > 0)
    # Ta sesja przeszła już drugi krok.
    (secret_dir / "sesja_widza").write_text(json.dumps([viewer.cookie, viewer.csrf]))
    blocked = Browser()
    guest = {"email": "gosc@example.test", "send": False}
    link = admin.call("POST", "/api/admin/invitations", guest)[1]["link"].split("#")[1]
    blocked.call("POST", "/api/join", {"token": link, "displayName": "Gość", "password": first_password, "terms": 1})
    person = next(row for row in admin.call("GET", "/api/admin/users")[1] if row["email"] == guest["email"])
    check("blokada działa od razu", admin.call("POST", f"/api/admin/users/{person['userId']}/block", {})[0] == 204
          and blocked.call("GET", "/api/movies")[0] == 401)
elif phase == "notices":
    address = f"{os.environ['FILMODEX_MAIL_URL']}/api/v1"
    for _ in range(90):
        with urllib.request.urlopen(f"{address}/search?query=to:widz@example.test", timeout=5) as reply:
            mails = [row["ID"] for row in json.load(reply)["messages"] if "prośb" in row["Subject"] or "powiadomienia" in row["Subject"]]
        if mails:
            break
        time.sleep(1)
    with urllib.request.urlopen(f"{address}/message/{mails[0]}", timeout=5) as reply:
        text = json.load(reply)["Text"]
    with urllib.request.urlopen(f"{address}/message/{mails[0]}/headers", timeout=5) as reply:
        headers = json.load(reply)
    check("mail z powiadomieniem ma treść i link do ustawień", len(mails) == 1 and "TMDB 909090" in text and "/account#notices" in text)
    link = headers["List-Unsubscribe"][0].strip("<>")
    check("nagłówki wyłączania jednym kliknięciem", headers["List-Unsubscribe-Post"] == ["List-Unsubscribe=One-Click"] and "/unsubscribe#" + link.rsplit("/", 1)[1] in text)
    # Tak robi program pocztowy: zwykły formularz, bez logowania i bez tokenu CSRF.
    request = urllib.request.Request(url + urllib.parse.urlparse(link).path, b"List-Unsubscribe=One-Click", {"Content-Type": "application/x-www-form-urlencoded"})
    with urllib.request.urlopen(request, timeout=20) as reply:
        check("wyłączenie bez logowania", reply.status == 204)
    (secret_dir / "wypis").write_text(link.rsplit("/", 1)[1])

    # Newsletter: zgoda, próbny mail, wysyłka, wypisanie jednym kliknięciem i drugi zaplanowany na później.
    letters = "/api/admin/newsletters"
    viewer = Browser()
    viewer.cookie, viewer.csrf = json.loads((secret_dir / "sesja_widza").read_text())
    check("newsletter domyślnie wyłączony", viewer.call("GET", "/api/account/newsletter")[1]["enabled"] is False and viewer.call("GET", letters)[0] == 403)
    check("zgoda na newsletter", viewer.call("PUT", "/api/account/newsletter", {"enabled": True})[0] == 204)

    def draft(subject, body):
        letter = admin.call("GET", f"{letters}/{admin.call('POST', letters, {})[1]['newsletterId']}")[1]
        saved = admin.call("PUT", f"{letters}/{letter['newsletterId']}", {"version": letter["version"], "kind": "html", "titles": [], "since": letter["since"], "until": letter["until"],
                           "showMax": 5, "whenEmpty": "text", "content": {"pl": {"subject": subject, "html": body}}})[1]
        return f"{letters}/{letter['newsletterId']}", saved["check"]

    letter, cleaned = draft("Newsletter ze smoke", "<p onclick='x()'>Treść newslettera</p><script>zly()</script><img src='https://sledzi.example/1.gif'>{{nowosci}}")
    check("czyszczenie treści newslettera", sorted(item["kind"] for item in cleaned["removed"]) == ["attribute", "image", "tag"] and cleaned["withList"])
    with urllib.request.urlopen(urllib.request.Request(f"{url}{letter}/preview", headers={"Cookie": admin.cookie}), timeout=20) as reply:
        policy, page = reply.headers.get_all("Content-Security-Policy"), reply.read().decode()
    check("podgląd ma jedne, ostrzejsze zasady ramki", len(policy) == 1 and policy[0].startswith("sandbox; default-src 'none'") and "Treść newslettera" in page and "zly()" not in page)
    check("start wysyłki newslettera", admin.call("POST", f"{letter}/send", {})[0] == 204)
    for _ in range(60):
        row = next(row for row in admin.call("GET", letters)[1]["newsletters"] if letter.endswith(row["newsletterId"]))
        if row["state"] == "done":
            break
        time.sleep(1)
    check("newsletter wysłany raz do jedynej chętnej osoby", (row["state"], row["people"], row["sent"], row["failed"]) == ("done", 1, 1, 0))
    with urllib.request.urlopen(f"{address}/search?query=subject:smoke", timeout=5) as reply:
        mails = json.load(reply)["messages"]
    with urllib.request.urlopen(f"{address}/message/{mails[0]['ID']}/headers", timeout=5) as reply:
        headers = json.load(reply)
    link = headers["List-Unsubscribe"][0].strip("<>")
    check("mail z newsletterem ma nagłówki wypisania", len(mails) == 1 and mails[0]["To"][0]["Address"] == "widz@example.test" and "/api/unsubscribe/newsletter/" in link
          and headers["List-Unsubscribe-Post"] == ["List-Unsubscribe=One-Click"])
    request = urllib.request.Request(url + urllib.parse.urlparse(link).path, b"List-Unsubscribe=One-Click", {"Content-Type": "application/x-www-form-urlencoded"})
    with urllib.request.urlopen(request, timeout=20) as reply:
        check("wypisanie z newslettera bez logowania", reply.status == 204 and viewer.call("GET", "/api/account/newsletter")[1]["enabled"] is False)
    (secret_dir / "wypis_newsletter").write_text(link.rsplit("/", 1)[1])
    later, _ = draft("Zaplanowany ze smoke", "<p>Na później</p>")
    check("newsletter zaplanowany", admin.call("POST", f"{later}/send", {"at": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(time.time() + 86400 * 30))})[0] == 204)
elif phase == "before_backup":
    plugin.wait(plugin.send_full(movies(plugin, 10, covers=10, fields=["descriptions", "genres", "countries", "people"])))
    plugin.send_covers()
    # Osobny drugi krok dla administratora, żeby po odtworzeniu sprawdzić zaszyfrowany sekret i kod z aplikacji.
    secret = admin.call("POST", "/api/account/totp", {})[1]["secret"]
    step = int(time.time()) // 30
    check("administrator włączył drugi krok", admin.call("POST", "/api/account/totp/confirm", {"code": totp(secret, step)})[0] == 200)
    saved = admin.call("GET", "/api/movies?available=true")[1]["movies"][0]
    admin.call("PUT", "/api/watchlist", {"mediaId": saved["mediaId"], "saved": True})
    admin.call("POST", "/api/searches", {"query": "genre=horror", "phrase": "horror", "name": "Z kopii"})
    check("śledzenie tytułu", admin.call("PUT", "/api/tracking", {"mediaId": saved["mediaId"]})[0] == 204)
    # Prawdziwy PNG bez kompresji, większy niż zwykły limit 6 MB, więc sprawdza też osobny limit nginx.
    chunk = lambda kind, data: struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    picture = (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 1700, 1600, 8, 2, 0, 0, 0))
               + chunk(b"IDAT", zlib.compress((b"\0" + b"\x20\x80\x90" * 1700) * 1600, 0)) + chunk(b"IEND", b""))
    upload = urllib.request.Request(f"{url}/api/account/avatar/file?x=0.5&y=0.5&size=1", picture, {"Cookie": admin.cookie, "X-CSRF-Token": admin.csrf, "Content-Type": "image/png"})
    with urllib.request.urlopen(upload, timeout=30) as reply:
        check("avatar z pliku większego niż 6 MB", reply.status == 204 and len(picture) > 7_000_000)
    own = admin.call("GET", "/api/session")[1]["user"]["avatar"]
    check("avatar jest mały i widać go od razu", own["image"].startswith("data:image/webp;base64,") and len(own["image"]) < 100_000)
    check("avatar pokazany wszystkim", admin.call("PUT", "/api/account/avatar/visibility", {"visibility": "everyone"})[0] == 204)
    server = admin.call("GET", "/api/servers/icons")[1]["servers"][0]
    check("serwer ma ikonę od początku", bool(server["icon"] and server["color"]) and server["image"] is None)
    upload = urllib.request.Request(f"{url}/api/admin/instances/{server['instanceId']}/icon/file", picture, {"Cookie": admin.cookie, "X-CSRF-Token": admin.csrf, "Content-Type": "image/png"})
    with urllib.request.urlopen(upload, timeout=30) as reply:
        check("ikona serwera z pliku większego niż 6 MB", reply.status == 204)
    upload = urllib.request.Request(f"{url}/api/admin/ratings/signs/imdb/file", picture, {"Cookie": admin.cookie, "X-CSRF-Token": admin.csrf, "Content-Type": "image/png"})
    with urllib.request.urlopen(upload, timeout=30) as reply:
        check("obrazek źródła ocen z pliku większego niż 6 MB", reply.status == 204)
    signs = admin.call("GET", "/api/ratings/signs")[1]["signs"]
    check("obrazek źródła ocen jest mały", [sign["source"] for sign in signs] == ["imdb"] and len(signs[0]["image"]) < 100_000)
    services = admin.call("GET", "/api/account/subscriptions")[1]["services"]
    check("subskrypcja wybrana i pokazana wszystkim", len(services) > 0
          and admin.call("PUT", "/api/account/subscriptions", {"service": services[0]["service"], "subscribed": True})[0] == 204
          and admin.call("PUT", "/api/account/subscriptions/settings", {"visibility": "everyone"})[0] == 204)
    with urllib.request.urlopen(url + "/", timeout=20) as reply:
        check("strona pozwala na obrazki data:, a na nic więcej z zewnątrz", "default-src 'self'; img-src 'self' data:;" in reply.headers["Content-Security-Policy"])
        check("strona nie zostaje w przeglądarce", reply.headers["Cache-Control"] == "no-cache")
    for path, kind in (("/sw.js", "application/javascript"), ("/manifest.pl.webmanifest", "application/manifest+json"), ("/version.json", "application/json")):
        with urllib.request.urlopen(url + path, timeout=20) as reply:
            check(f"{path} do instalacji z przeglądarki", reply.headers["Content-Type"] == kind and reply.headers["Cache-Control"] == "no-cache")
    listed = admin.call("POST", "/api/lists", {"name": "Lista ze smoke", "visibility": "everyone"})[1]["listId"]
    check("własna lista z tytułem", admin.call("PUT", "/api/lists/titles", {"listId": listed, "mediaId": saved["mediaId"], "listed": True})[0] == 204
          and admin.call("POST", "/api/lists/read?lang=pl", {"listId": listed})[1]["total"] == 1)
    viewer = Browser()
    viewer.call("POST", "/api/session", {"email": "widz@example.test", "password": "drugie haslo widza"})
    check("publiczną listę widzi inna osoba", viewer.call("POST", "/api/lists/read?lang=pl", {"listId": listed})[1]["list"]["name"] == "Lista ze smoke")
    admin.call("PUT", "/api/lists", {"listId": listed, "name": "Lista ze smoke", "visibility": "me"})
    check("lista prywatna wygląda jak nieistniejąca", viewer.call("POST", "/api/lists/read?lang=pl", {"listId": listed})
          == viewer.call("POST", "/api/lists/read?lang=pl", {"listId": "00000000-0000-4000-8000-000000000000"}) and viewer.call("POST", "/api/lists/read?lang=pl", {"listId": listed})[0] == 404)
    admin.call("PUT", "/api/lists", {"listId": listed, "name": "Lista ze smoke", "visibility": "everyone"})
    (secret_dir / "lista").write_text(listed)
    check("statystyki liczą obejrzane tytuły", admin.call("GET", "/api/stats?lang=pl")[1]["films"] > 0 and viewer.call("GET", "/api/stats?lang=pl")[1]["films"] == 0)
    watched = admin.call("GET", "/api/admin/files/overview")[1]
    check("portal mówi, na ilu kontach opiera się „nikt”", any(row["linked"] == 1 for row in watched["servers"]) and any(row["key"] == "unwatched" for row in watched["presets"]))
    feed = urllib.parse.urlparse(admin.call("POST", "/api/tracking/link", {})[1]["url"]).path
    with urllib.request.urlopen(url + feed, timeout=20) as reply:
        check("prywatny kalendarz bez logowania", reply.read().startswith(b"BEGIN:VCALENDAR") and reply.headers["Cache-Control"] == "no-store")
    cover = next(row["coverUrl"] for row in admin.call("GET", "/api/movies?available=true")[1]["movies"] if row["coverUrl"])
    check("prośba czeka na liście", admin.call("GET", "/api/admin/requests?state=accepted")[1]["counts"]["accepted"] == 1)
    tidy = "/api/admin/tidy"
    # Dane testowe mają filmy w 1080p i 4K, więc przy progu 4K część jest „słaba”.
    check("próg jakości", admin.call("PUT", f"{tidy}/settings/{plugin.instance_id}", {"lowBelow": 2160})[0] == 204)
    files = "/api/admin/files"
    view = next(preset for preset in admin.call("GET", f"{files}/overview")[1]["presets"] if preset["key"] == "low")
    query = "area=quality&lang=pl&filter=" + urllib.parse.quote(json.dumps(view["view"]["filter"]))
    low = admin.call("GET", f"{files}?{query}")[1]
    check("gotowy filtr liczy pliki", low["total"] > 0 and view["count"] == low["files"] and low["rows"][0]["file"]["size"] > 0)
    skip = {"instanceId": plugin.instance_id, "mediaId": low["rows"][0]["mediaId"], "area": "quality", "skipped": True}
    check("pominięcie tytułu", admin.call("PUT", f"{tidy}/skips", skip)[0] == 204 and admin.call("GET", f"{files}?{query}")[1]["total"] == low["total"] - 1)
    check("własny filtr zapisany", admin.call("POST", f"{files}/filters", {"name": "Filtr z kopii", "view": view["view"], "shared": False})[0] == 200)
    with urllib.request.urlopen(urllib.request.Request(f"{url}{files}/export?{query}&column=size", headers={"Cookie": admin.cookie}), timeout=20) as reply:
        check("eksport CSV", reply.headers["Content-Type"].startswith("text/csv") and len(reply.read().decode("utf-8-sig").strip().splitlines()) == low["total"])
    (secret_dir / "odtworzenie").write_text(json.dumps([secret, step, saved["mediaId"], cover, plugin.status()[1]["lastRevision"]]))
elif phase == "auto_backup":
    # Kopia z panelu: najpierw potwierdzony folder, potem kopia sprawdzona i widoczna na liście.
    path = "/api/admin/backups"
    def wait(done):
        for _ in range(60):
            now = admin.call("GET", path)[1]
            if done(now):
                return now
            time.sleep(1)
        sys.exit(f"BŁĄD: kopie: {now['problem']} {now['folder']}")
    check("bez potwierdzenia folder czeka", wait(lambda now: now["folder"]["status"] != "missing")["folder"]["status"] == "unconfirmed")
    check("folder przyjęty", admin.call("POST", f"{path}/folder", {})[0] == 202 and wait(lambda now: now["folder"]["status"] == "ok"))
    check("kopia uruchomiona", admin.call("POST", f"{path}/run", {})[0] == 202)
    last = wait(lambda now: now["runs"] and now["runs"][0]["status"] in ("done", "failed"))["runs"][0]
    check("kopia z panelu sprawdzona", last["status"] == "done" and last["bytes"] > 0)
elif phase == "after_backup":
    # Dane nowsze niż kopia: nowy film z serwera i pusta lista.
    late = movies(plugin, 11)
    plugin.wait([plugin.send_changes(upserts=late[-1:])])
    saved = json.loads((secret_dir / "odtworzenie").read_text())[2]
    admin.call("PUT", "/api/watchlist", {"mediaId": saved, "saved": False})
    check("zmiany po kopii zapisane", admin.call("GET", "/api/movies?available=true")[1]["total"] == 11
          and saved not in [row["mediaId"] for row in admin.call("GET", "/api/watchlist")[1]["movies"]])
    check("cała historia usunięta po kopii", admin.call("DELETE", "/api/history")[0] == 204 and admin.call("GET", "/api/history")[1]["total"] == 0)
    check("wyłączone podpowiedzi usuwają zaznaczenia", admin.call("PUT", "/api/suggestions/settings", {"enabled": False})[0] == 204
          and admin.call("GET", "/api/suggestions")[1] == {"state": "off"} and admin.call("GET", "/api/suggestions/settings")[1]["hidden"] == [])
    link, _ = json.loads((secret_dir / "powiazanie").read_text())
    check("stary stan z serwera już nie wraca", plugin.send_links("history", link, [{"copyId": movies(plugin, 1)[0]["copyId"], "watched": True, "watchedAt": "2026-05-01T20:15:00Z", "dateKind": "played"}], 9) == 1
          and admin.call("GET", "/api/history")[1]["total"] == 0)
    (secret_dir / "licznik").write_text(str(plugin.revision))
elif phase == "restored":
    secret, step, saved, cover, revision = json.loads((secret_dir / "odtworzenie").read_text())
    check("sesje sprzed odtworzenia nie działają", admin.call("GET", "/api/movies")[0] == 401)
    admin = Browser()
    reply = admin.call("POST", "/api/session", {"email": "smoke@example.test", "password": "haslo do smoke testu"})[1]
    check("po odtworzeniu nadal jest drugi krok", reply == {"secondStep": True})
    code = totp(secret, max(int(time.time()) // 30, step + 1))
    check("kod z aplikacji działa po odtworzeniu", admin.call("POST", "/api/session/second-step", {"code": code})[0] == 200)
    rows = {row["subject"]: row for row in admin.call("GET", "/api/admin/newsletters")[1]["newsletters"]}
    check("newsletter wrócił z wynikiem, a zaplanowany czeka jako szkic", (rows["Newsletter ze smoke"]["state"], rows["Newsletter ze smoke"]["sent"]) == ("done", 1)
          and (rows["Zaplanowany ze smoke"]["state"], rows["Zaplanowany ze smoke"]["scheduledAt"]) == ("draft", None))
    skipped = admin.call("GET", "/api/admin/files?area=quality&skipped=true")[1]["total"]
    files = admin.call("GET", "/api/admin/files/overview")[1]
    check("pominięcie, próg jakości i własny filtr wróciły z kopii", (skipped, files["servers"][0]["lowBelow"], [row["name"] for row in files["own"]]) == (1, 2160, ["Filtr z kopii"]))
    check("zapisane wyszukiwanie wróciło z kopii", "Z kopii" in [row["name"] for row in admin.call("GET", "/api/searches")[1]["saved"]])
    check("lista wróciła z kopii", saved in [row["mediaId"] for row in admin.call("GET", "/api/watchlist")[1]["movies"]])
    check("własna lista wróciła z kopii jako prywatna", [(row["name"], row["visibility"], row["titles"]) for row in admin.call("GET", "/api/lists")[1]["own"]] == [("Lista ze smoke", "me", 1)])
    choice = admin.call("GET", "/api/suggestions/settings")[1]
    check("podpowiedzi i ukryty tytuł wróciły z kopii", choice["enabled"] and len(choice["hidden"]) == 1)
    group = admin.call("GET", "/api/together")[1]
    check("grupa wróciła z kopii", [row["name"] for row in group["groups"]] == ["Grupa ze smoke"])
    link, media = json.loads((secret_dir / "powiazanie").read_text())
    mine = admin.call("GET", f"/api/movies/{media}/mine")[1]
    check("historia, serce, ocena i powiązanie wróciły z kopii", admin.call("GET", "/api/history")[1]["total"] == 4 and mine["history"]["watched"] and mine["rating"] == 6
          and [heart["favorite"] for heart in mine["hearts"]] == [True] and plugin.call("GET", f"/links/{link}")[1]["state"] == "active")
    check("plugin widzi starszą rewizję historii, więc wyśle ją od nowa", plugin.status()[1]["history"]["links"][0]["lastRevision"] == 1)
    with urllib.request.urlopen(urllib.request.Request(url + cover, headers={"Cookie": admin.cookie}), timeout=20) as reply:
        check("okładka wróciła z kopii", reply.read(4) == b"RIFF")
    with urllib.request.urlopen(urllib.request.Request(url + "/api/vod-logos/logo.png", headers={"Cookie": admin.cookie}), timeout=20) as reply:
        check("logo serwisu wróciło z kopii", reply.read(4) == b"RIFF")
    person = admin.call("GET", "/api/people/71?lang=pl")[1]
    with urllib.request.urlopen(urllib.request.Request(url + person["photoUrl"], headers={"Cookie": admin.cookie}), timeout=20) as reply:
        check("osoba, zdjęcie, kolekcja i zwiastun wróciły z kopii", reply.read(4) == b"RIFF" and person["birthday"] == "1970-02-03" and admin.call("GET", "/api/collections/70")[1]["ready"]
              and admin.call("GET", f"/api/movies/{person['titles'][0]['movie']['mediaId']}")[1]["trailer"])
    with urllib.request.urlopen(urllib.request.Request(url + admin.call("POST", "/api/people/faces", {"personIds": [71]})[1]["faces"][0]["faceUrl"], headers={"Cookie": admin.cookie}), timeout=20) as reply:
        check("małe zdjęcie osoby wróciło z kopii", reply.read(4) == b"RIFF")
    # Biografii w kopii nie ma, więc otwarcie strony zamówiło ją od nowa.
    for _ in range(40):
        if person["biography"]:
            break
        time.sleep(1)
        person = admin.call("GET", "/api/people/71?lang=pl")[1]
    check("biografia po odtworzeniu przyszła z TMDB", person["biography"] == {"text": "Opis osoby z atrapy.", "language": "pl"})
    asked = admin.call("GET", "/api/admin/requests?state=accepted&lang=pl")[1]["requests"][0]
    with urllib.request.urlopen(urllib.request.Request(url + asked["title"]["posterUrl"], headers={"Cookie": admin.cookie}), timeout=20) as reply:
        check("prośba z tytułem, plakatem i osobą wróciła z kopii", reply.read(4) == b"RIFF" and asked["title"]["title"] == "Film z atrapy" and asked["people"] == ["Widz"])
    for text, query in (("bez polskich znaków", "zloty%20swit"), ("z literówką", "zlotyy%20swiit")):
        check(f"wyszukiwanie {text} po odtworzeniu", admin.call("GET", f"/api/movies?lang=pl&q={query}")[1]["total"] > 0)
    check("filtry po odtworzeniu", admin.call("GET", "/api/movies?resolution=4K&audio=pol&available=true")[1]["total"] > 0)
    check("kraje i osoby po odtworzeniu", admin.call("GET", "/api/movies?country=PL&q=rezyser")[1]["total"] > 0)
    status, reply = plugin.status()
    check("plugin łączy się tym samym sekretem", status == 200 and reply["status"] == "active")
    counter = int((secret_dir / "licznik").read_text())
    check("portal zna rewizję wyższą niż plugin, więc plugin od razu porówna listy", counter > revision and reply["lastRevision"] > counter)
    check("film nowszy niż kopia zniknął", admin.call("GET", "/api/movies?available=true")[1]["total"] == 10)
    # Sumy wróciły z tej samej kopii co dane, więc porównanie znajduje dokładnie to, czego brakuje.
    plugin.revision = reply["lastRevision"]
    now = movies(plugin, 11, covers=10, fields=["descriptions", "genres", "countries", "people"])
    send, gone = plugin.compare(now)
    check("po odtworzeniu porównanie znajduje film nowszy niż kopia", now[-1]["copyId"] in [item["copyId"] for item in send])
    plugin.wait([plugin.send_changes(send, gone)])
    check("same różnice wystarczą do zgodności", plugin.compare(now) == ([], []))
    check("ekran serwerów ma potwierdzenie całej listy", next(row for row in admin.call("GET", "/api/admin/instances")[1] if row["instanceId"] == plugin.instance_id)["comparedAt"])
    ask = f"/api/admin/instances/{plugin.instance_id}/full-sync"
    check("prośba o pełną listę dociera do pluginu", admin.call("POST", ask, {})[0] == 200 and plugin.status()[1]["fullSync"])
    plugin.wait(plugin.send_full(now))
    state = admin.call("GET", f"/api/admin/instances/{plugin.instance_id}/libraries")[1]["fullSync"]
    check("pełna lista wykonana i policzona", (state["state"], state["received"], state["removed"]) == ("done", 11, 0) and "fullSync" not in plugin.status()[1])
    check("porównanie przywraca film nowszy niż kopia", admin.call("GET", "/api/movies?available=true")[1]["total"] == 11)
elif phase == "rescue":
    viewer = Browser()
    viewer.call("POST", "/api/session", {"email": "widz@example.test", "password": "drugie haslo widza"})
    check("polecenie na serwerze wyłączyło drugi krok", viewer.call("GET", "/api/movies")[0] == 200)
else:
    waiting = Browser()
    waiting.cookie, code = json.loads((secret_dir / "drugi_krok").read_text())
    check("logowanie zaczęte przed restartem kończy kod odzyskiwania", waiting.call("POST", "/api/session/second-step", {"code": code})[0] == 200
          and waiting.call("GET", "/api/movies")[0] == 200)
    again = Browser()
    again.call("POST", "/api/session", {"email": "widz@example.test", "password": "drugie haslo widza"})
    check("kod odzyskiwania działa raz", again.call("POST", "/api/session/second-step", {"code": code})[0] == 422)
    check("sesja przetrwała restart", (admin.call("GET", "/api/session")[1]["user"] or {}).get("email") == "smoke@example.test")
    check("skórka przetrwała restart", admin.call("GET", "/api/session")[1]["skin"] == {"own": "poster", "default": "archive"})
    check("zapisane wyszukiwanie przetrwało restart", [row["name"] for row in admin.call("GET", "/api/searches")[1]["saved"]] == ["Moje"])
    check("lista przetrwała restart", admin.call("GET", "/api/watchlist")[1]["total"] == 1)
    check("instancja przetrwała restart", Plugin(url, plugin.instance_id, plugin.secret).status()[1]["status"] == "active")
    check("katalog i dostępność przetrwały restart", admin.call("GET", "/api/movies?available=true")[1]["total"] == 10)
    check("wyłączone konto testowe straciło sesję", test.call("GET", "/api/session")[1]["user"] is None)
    cli_state = secret_dir / "atrapa.json"
    cli_state.write_text(json.dumps({**vars(plugin), "url": url}))
    done = subprocess.run([sys.executable, "-B", Path(__file__).parent.parent / "tools/atrapa_pluginu.py", "--stan", cli_state,
                           "importuj", "--filmow", "5", "--bez-id", "1"], capture_output=True, text=True)
    check("polecenie importuj z manuala", done.returncode == 0 and "zapisane: 6" in done.stdout and "wysłane okładki:" in done.stdout)
