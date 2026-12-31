# Dla programistów

*English version: [../DEVELOPMENT.md](../DEVELOPMENT.md)*

Komentarze w kodzie, nazwy testów i komunikaty skryptów są po polsku. Zgłoszenia i zmiany możesz opisywać po polsku lub angielsku.

Portal zbudujesz ze źródeł poleceniami:

```
export FILMODEX_IMAGES=filmodex- FILMODEX_TAG=local
export COMPOSE_FILE=compose.yaml:compose.build.yaml
docker compose up -d --build --wait
```

## Budowa

| Folder | Co zawiera |
|---|---|
| `src/Filmodex.Api` | API dla WWW i pluginu |
| `src/Filmodex.Worker` | zadania w tle: import w `Import/`, poczta w `Mail/`, dane z TMDB w `Vod/`, lista odcinków z TVDB w `Tvdb/`, oceny z IMDb i MDBList w `Ratings/`, adaptacje z Wikidaty w `Adaptations/` |
| `src/Filmodex.Backup` | automatyczne kopie obu baz i obrazków, osobny kontener |
| `src/Filmodex.Migrations` | migracje obu baz, pliki SQL w `Scripts/` |
| `src/Filmodex.Data` | role bazy i połączenia |
| `src/Filmodex.Images` | sprawdzanie i zmniejszanie obrazów, wspólne dla okładek i logotypów |
| `src/Filmodex.Pictures` | jedyne miejsce, które zapisuje, czyta i usuwa pliki obrazków: folder albo S3 |
| `web` | strona WWW, React + TypeScript |
| `db/bootstrap.sh` | tworzy role i bazy, ustawia hasła |
| `openapi` | opis API pluginu |
| `tools/atrapa_pluginu.py` | mock pluginu do prób bez Jellyfina |
| `docker`, `compose.yaml` | obrazy i uruchomienie całości |
| `tests` | testy na prawdziwym PostgreSQL w kontenerze |

## Bazy i role

Jeden serwer PostgreSQL, dwie bazy. Każda rola ma własne hasło.

| Rola | Baza | Dostęp | Kto używa |
|---|---|---|---|
| `filmodex_migrator` | obie | zmienia strukturę | tylko `migrations` |
| `filmodex_identity` | `filmodex` | schemat `identity` | API |
| `filmodex_catalog` | `filmodex` | schemat `catalog` | API, worker |
| `filmodex_availability` | `filmodex` | schemat `availability` | API, worker |
| `filmodex_user_data` | `filmodex` | schemat `user_data` | API |
| `filmodex_search` | `filmodex` | odczyt wskazanych tabel z `catalog` i `availability` | API |
| `filmodex_secrets_api` | `filmodex_secrets` | rejestracja, sekrety pluginów, Google; ustawienia SMTP; klucze TMDB/TVDB/MDBList, hasło SMTP i treść wiadomości tylko zapisuje | API |
| `filmodex_secrets_worker` | `filmodex_secrets` | odczyt kluczy TMDB/TVDB/MDBList, ustawień i hasła SMTP; wysyłka z queue poczty | worker |
| `filmodex_backup` | obie | odczyt wszystkiego, zapis tylko w schemacie `backup` | kopie |

## Kto widzi dostępność

Decyduje jedna funkcja w bazie: `availability.visible_copies(użytkownik)`. Każde zapytanie o kopie, także filtr, lista jego wartości i licznik, musi z niej korzystać.

## Wyszukiwanie i lista „Chcę obejrzeć”

- Filtry z adresu czyta tylko `MovieFilter`, a warunki układa `MovieSearch.ConditionsAsync`. Używają ich lista, liczniki (`MovieSearch.Facets.cs`), „Chcę obejrzeć” i „Odśwież wszystkie pasujące”. Nowy filtr dodaj w obu miejscach i w licznikach. Test `SyncTests.Filters` sprawdza, że każdy licznik zgadza się z listą.
- Powtórzony parametr to kilka wartości (najwyżej 20). Zła wartość daje `400 invalid_filter`.
- Liczniki pytaj z plików zebranych raz (`files`), bez złączeń między wynikami pośrednimi. Tuż po dużym imporcie baza nie zna ich wielkości i takie złączenie trwało 14 sekund.
- Wyszukiwarka jest w górnym pasku (`SearchBox`), a podpowiedzi daje `GET /api/movies/suggest`. Nie zwracają niczego o serwerach. Drugiego pola wyszukiwania nie dodawaj.
- **Fraza na filtry:** `GET /api/movies/phrase` zwraca filtry o tych samych nazwach co w adresie, a strona po prostu na niego przechodzi. `Search/Phrase.cs` rozpoznaje słowa i nie zna bazy, `PhraseReader` sprawdza w katalogu, co jest tytułem. Zwykłe `?q=` zawsze szuka dokładnie wpisanych słów.
- **Słowniki** to `Search/slowa.pl.json` i `Search/slowa.en.json`. Nowe słowo dopisz w pliku języka, a przykład w `tests/Filmodex.Tests/frazy.txt`. Gatunki, kraje i serwisy spoza słowników portal bierze ze swoich danych.
- **Gdzie szukamy:** `MovieSearch.Match.cs`, w kolejności z `Places`. Każde słowo jest osobnym `LIKE`, bo tylko wtedy działają indeksy `pg_trgm`. Tytuły odcinków z plików pytaj zawsze przez `visible_copies`.
- **Tego, czego ktoś szuka, nie ma w logach.** nginx zapisuje samą ścieżkę. Zapisane wyszukiwania czyta tylko `SavedSearches`, a ich treść jest zawsze w body requestu.
- Tytuły i nazwiska upraszcza funkcja `catalog.search_text`. Gatunki łączy słownik w `catalog.genre_keys`, a kraje słownik w `catalog.country_codes`: kod ISO albo, gdy nazwa jest nieznana, tekst z importu. Kolumny z wynikiem liczą się przy zapisie, więc zmiana którejś funkcji wymaga w nowej migracji także ich przeliczenia.
- **Lista jest prywatna.** Czyta ją i zmienia tylko `Watchlist`, zawsze dla zalogowanej osoby. Nie zapisuj jej w dzienniku ani logach, nie licz osób i nie wkładaj identyfikatora filmu do adresu.

## Historia, ulubione i oceny

- **Wszystko jest w schemacie `user_data`**, a kod w `Personal/` i `Plugin/LinkEndpoints.cs`. Rola wyszukiwarki tych tabel nie czyta: dostaje gotowe listy ID, a z ocen tylko widok `catalog.community_ratings` ze średnią i liczbą głosów.
- **O serwerach rola `user_data` wie tyle, ile zwrócą funkcje** `user_data.servers`, `title_copies`, `title_parts`, `episodes_due` i `lock_copies`.
- **Tytuł składa się z części**: film ma jedną, a serial po jednej na odcinek (`1x5`). Zapis tworzy tylko `availability.copy_parts`, a strona dostaje go w polu `parts`.
- **Co jest obejrzane, mówi tylko widok `user_data.watched`.** Łączy stan z serwerów (`watch_states`) z własnymi oznaczeniami (`watch_marks`).
- **Cudzą historię czyta tylko `WatchHistory.PeopleAsync`.** Zwraca liczbę osób i nazwy tych, które się zgodziły, tak samo dla administratora. Nie dodawaj tam odcinków ani dat, bo zdradziłyby zawartość cudzych serwerów.
- **Powiązanie kończy baza** (`availability.end_links`), gdy znika przypisanie albo serwer jest cofnięty.
- **Prośby o ulubione:** plugin czeka do 45 s w `GET /favorites/requests`. Budzi go `FavoriteSignal`: jedno zapytanie na sekundę na replikę, bez względu na liczbę serwerów.

## Podpowiedzi „co obejrzeć”

Kod jest w `Suggestions/`.

- **`TasteRanking` układa listę** i nie zna bazy, sieci ani zegara. Wagi są stałymi na początku pliku. Zmianę wag sprawdź w `TasteTests`, gdzie test `Przykladowe_profile` wypisuje pierwsze dziesiątki dla trzech zmyślonych osób.
- **`TasteCatalogSource` trzyma w pamięci cechy tytułów**, wspólne dla wszystkich, i odświeża je w tle co `Suggestions:CatalogSeconds` (300). Nie wkładaj tam niczego o osobach.
- **Wyniku i gustu nigdzie nie zapisujemy**, także w pamięci. `SuggestionChoices` czyta sygnały przy każdym wejściu, dlatego usunięcie historii działa od razu.
- **Nowy sygnał** dodaj w `SuggestionChoices.ReadAsync`, a nową cechę w `TasteCatalog.Read`. Do obu potrzebny jest tekst powodu w `web/src/suggestions.ts` i w słownikach.

## Znajomi, grupy i wspólny wybór

Kod jest w `Together/`, reguły w bazie w `0038_znajomi_i_grupy.sql`.

- **Historię bez zgody odsiewa samo zapytanie.** `GroupChoice` nie czyta jej wcale, więc wynik nie może od niej zależeć. Nie dodawaj tam niczego, co zależy od osoby bez zgody: ani liczby, ani ikony, ani średniej ocen.
- **Powód mówi o grupie.** `GroupRanking` wymienia tylko gatunek, kraj albo dekadę, które lubią co najmniej dwie osoby i których nikt nie unika.
- **Numery osób, grup i głosowań są w body requestu**, a w adresie strony po `#`. Dlatego odczyty też są przez `POST`.
- **Nieznana, ukryta i zablokowana osoba dają tę samą odpowiedź** (`Friends.Nobody`).
- **Każda zmiana grupy i głosowania blokuje najpierw wiersz grupy** (`Groups.LockAsync`). Głosowanie kończy tylko `user_data.end_vote`.
- **Nic z tego nie trafia do logów ani do `AuditLog`.**

## Kalendarz i śledzenie

Kod jest w `Calendar/`, reguły w bazie w `0039_kalendarz_i_sledzenie.sql`.

- **Daty dla jednej osoby czytaj z widoku `catalog.premiere_dates`** (śledzenie, powiadomienia, kalendarz w telefonie), **a daty z krajami i rolami z widoku `catalog.calendar_dates`.** Rozstrzyga, czy odcinek jest z TVDB czy z TMDB, i czy dane są jeszcze ważne. `day` jest puste, gdy dzień jest nieznany. Nie wstawiaj tam pierwszego dnia miesiąca ani roku.
- **Kolejność w dniu ustala `PremiereDates.EntriesAsync`** (`Rank`, potem popularność z `catalog.title_popularity`). Korzysta z niej też strona główna. `worldOnly` mówi stronie, co wolno zwinąć.
- **Premiera to dzień, a nie chwila.** Nie przeliczaj jej na strefę. Strefa osoby (`mail_preferences.time_zone`) mówi tylko, kiedy u niej zaczyna się dzień.
- **Powiadomienia tworzy `user_data.collect_tracking(at)`**, zawsze na końcu `collect_events`. Własna pora w argumencie służy testom. Co już powiedziano, pamięta `user_data.track_told`.
- **Co jest nowością z serwera, mówi `user_data.news_from(serwer)`.** NULL znaczy ciszę: pierwszy import, odtworzona kopia, długa przerwa. Nowe powiadomienie o plikach musi z niej korzystać.
- **Śledzenie jest prywatne tak jak „Chcę obejrzeć”.** Numer tytułu jest w body requestu, a worker dowiaduje się tylko, czy ktokolwiek śledzi tytuł (`catalog.is_tracked`).
- **Adres kalendarza to sekret.** nginx niczego o nim nie zapisuje (`location /api/calendar/feed/`), a API nie może logować adresów requestów.

### Wyszukiwanie premier

Pyta tylko worker (`Vod/PremiereFinder.cs`), reguły są w bazie w `0042_premiery_i_subskrypcje.sql`, liczby pytań w `PremierePlan.cs`.

- **Co jest premierą, mówi jedna funkcja w bazie.** Nie ustalaj tego drugi raz w API ani na stronie.
- **Tytuł z wyszukiwania ma `added_by = 'premiere'`.** Nowe miejsce typu „nowo dodane” albo statystyki musi go pominąć.
- **Czy ktoś używa tytułu, mówi `catalog.is_used`.** Worker nie dowiaduje się kto ani jak.
- **Nazwę platformy bierz tylko ze źródła**, przez `Platforms.Known`. Nieznany tekst pomijaj.

## Subskrypcje

Kod jest w `Personal/Subscriptions.cs`. Kto czyje widzi, mówi tylko `user_data.visible_subscriptions`, bez wyjątku dla administratora. Odmiany serwisu łączy `catalog.service_key`. Zmian nie zapisuj w `AuditLog`.

## Ikony serwerów

Kod jest w `Plugin/ServerIcons.cs`, a na stronie w `servers.ts` i `components/ServerIcon.tsx`.

- **Nazwę serwera pokazuj przez `ServerName`**, a przed zdaniem z nazwą daj `ServerIcon` albo `ServerIcons`. Podawaj numer serwera, a nazwę tylko wtedy, gdy numeru nie ma.
- **Lista ikon i kolorów jest w trzech miejscach:** `servers.ts`, `variables.css` i migracja `0044`. Pilnuje tego `ServerIcons.test.tsx`. Nowa ikona bez nowej migracji jest tylko do wyboru, a wtedy trzeba zmienić ten test.

## Tytuły

Reguły są w bazie, w `0052_tytuly_w_jezyku_portalu.sql`.

- **Który tytuł widać, mówi tylko `catalog.best_title`.** Ten sam parametr przyjmuje język strony albo kolejność użytkownika, np. `pl,en,original`. Gotowe odpowiedzi są w `catalog.shown_titles`, a wybiera z nich `catalog.title_in`. Nie sortuj `media_titles` po języku w nowym zapytaniu.
- **Lista łączy się z `shown_titles`** przez `MovieSearch.BestTitle(osoba, język)`, a pojedynczy tytuł daje `catalog.shown_title(film, catalog.titles_for(osoba, język))`. Zawsze podawaj osobę, bo może mieć własny wybór.
- **Sortuj po tym, co widać**, a szukaj w `catalog.searched_titles`, gdzie są wszystkie wersje.
- **Nazwę z serwera podawaj tylko przez `availability.server_titles`.** Funkcja sprawdza dostęp. `media_titles` ma też nazwy z serwerów, więc nie wysyłaj ich do przeglądarki.
- **Tytuł dodany przez portal zaczyna w kwarantannie** (`media.incomplete`). Odsłania go tylko `catalog.complete_titles` i zmiana `added_by` na `request`.
- **Tytułu zastępczego z TMDB nie zapisuj jako tłumaczenia.** Prawdziwe wersje daje `TmdbClient.NamesOf`.

## Znaki źródeł ocen

Rysunki są w `web/src/signs.ts`, a obrazki administratora w `Ratings/RatingSigns.cs`.

- **Znak pokazuj przez `SourceSign`**, a ocenę z nazwą przez `SourceScore` albo `Rating`.
- **Nowe źródło wymaga znaku i nazwy w obu językach.** Pilnuje tego `RatingSigns.test.tsx`. Znak nie może przypominać logo serwisu.

## Ocenianie

Taśma jest w `components/MyRating.tsx`, a zapis i gesty w `useMyRating.ts`.

- **Ten sam komponent wszędzie.** Na listach ma `low`. Nowego miejsca do oceniania nie rób z osobnych przycisków.
- **`myRating` w kafelku to zawsze ocena osoby, która pyta** (`Personal/TileMarks.cs`). Cudzej oceny nie oddaje żaden adres.
- **`touch-action: pan-y` jest konieczne.** Bez niego przewijanie strony palcem ocenia tytuł.

## Listy i statystyki

Kod jest w `Lists/` i `Stats/`, reguły w bazie w `0041_listy_i_statystyki.sql`.

- **Kto widzi listę, rozstrzyga tylko `user_data.readable_lists(osoba, lista)`.** Lista prywatna, ukryta, cudza po blokadzie i nieistniejąca dają tę samą odpowiedź `unknown_list`. Moderator ma osobną funkcję `moderated_lists`, która zna wyłącznie listy publiczne po zgłoszeniu albo ukryciu.
- **Numer listy jest w body requestu**, a w adresie strony po `#`, tak jak numery osób i grup.
- **`/api/stats` nie ma parametru z osobą.** Nie dodawaj go. Wyniku nie zapisujemy ani nie trzymamy w pamięci.
- **O oglądaniu na serwerze administrator dowiaduje się tylko z `user_data.touched_titles`**, czyli „ktoś” albo nic. Nie rozszerzaj jej o liczbę, datę ani odcinek.
- **Wykres to tabela** (`components/BarTable.tsx`): pasek powtarza liczbę obok, więc nie potrzebuje koloru ani legendy.

## Kto zmienia katalog

Import (`CatalogMatcher` w workerze) i człowiek (`Moderation` w API). Obaj trzymają tę samą blokadę z `CatalogRules.Lock`. Kto zmienia też przypisanie kopii, wcześniej blokuje wiersz w `availability.sync_queues`. Tej kolejności nie wolno odwrócić, bo procesy zablokują się nawzajem.

**Checksumy (`copies.item_check`):**

- Zapisuje je worker razem z kopią, a oddaje je `SyncCompare`. Portal ich nie przelicza.
- Codzienna pełna lista już nie przychodzi. Gdy zmiana w portalu wymaga treści, której nie zapisano, poproś o kopie przez `RefreshService` (`RereadAsync`, `RereadGroupAsync`). Do ich przyjścia suma jest pusta.
- Migracja, po której kopie trzeba odczytać od nowa, ustawia `item_check = NULL`.
- `last_sync_at` to potwierdzenie całej listy. Niepełny przebieg ustawia tylko `last_run_at` i `partial_at`.

Nowe pole do ręcznej edycji dodaje się w `CatalogEditor.Fields`, a import musi sprawdzać `manual_fields`.

### Seriale

- Serial to `catalog.media` z typem `series`. Odcinki są tylko w `availability.copies`: `type = 'episode'`, a serial wskazuje `series_copy_id`. Wpis serialu też tam jest (`type = 'series'`), ale nie jest plikiem, więc `visible_copies` go pomija.
- Odcinek ma w `media_id` swój serial, a w `pending_reason` powód serialu albo `no_series`, gdy serialu nie ma. Oba pola przepisuje wyzwalacz `episodes_follow_series`, więc import i moderacja zmieniają tylko wpis serialu.
- Sezon nie ma własnej tabeli, wynika z `season_number`. Sezony na stronę serialu składa `Seasons.Build`.
- Klucz grupy (`match_key`) serialu zaczyna się od `series:`, bo ten sam numer TMDB może oznaczać film i serial. Odcinek nie ma klucza.

## Role i sekrety

| Rola | Sprawdza ją w API |
|---|---|
| główny administrator | polityka `MainAdmin` |
| moderator | polityka `ModerateCatalog` |
| administrator serwera | `RequireOwnInstance()` na adresie z `{instanceId}` |

- **Adresy e-mail** zwracają tylko endpointy głównego administratora i własne konto. Innym pokazuj `display_name`.
- **Działania na kontach, serwerach i ustawieniach** zapisuj przez `AuditLog`. Bez haseł, tokenów i linków.
- **Hasło SMTP i treść wiadomości** API szyfruje kluczem publicznym workera (`WorkerSeal`) i nie umie ich odczytać. Klucz prywatny jest w `secrets/worker_encryption_key` i ma go tylko worker.

- **Nową sesję tworzy tylko `SignIn`.** Każdy nowy sposób logowania musi przejść przez `FirstStepAsync`, inaczej ominie drugi krok.
- **Zmiany zabezpieczeń konta** dodawaj w grupie `changes` w `SecurityEndpoints`, bo ona wymaga świeżego potwierdzenia tożsamości.
- **Sekret TOTP i sekret Google** API szyfruje kluczem z `secrets/api_encryption_keys`. Kody odzyskiwania są w bazie tylko jako hashe.

## Limity obciążenia

`RequestLimits` liczy requesty w pamięci każdej repliki, osobno dla osoby, serwera Jellyfin albo adresu niezalogowanego:

| Rodzaj | Na minutę |
|---|---|
| wyszukiwanie z tekstem | 240, a naraz najwyżej 4 w replice, razem z podpowiedziami |
| podpowiedzi wyszukiwarki | 300 |
| okładki | 3000 |
| plugin | 3000 |
| pozostałe | 600 |

Drogi endpoint oznacz przez `LoadAttribute`. Próby haseł, kodów i linków liczy osobno `RateLimiter` w bazie, wspólnie dla replik.

## Ręczne odświeżanie

- `RefreshService` wstawia film do `catalog.tmdb_queue` z priorytetem 1 i zapisuje prośby do serwerów w `availability.refresh_requests`. Plugin odbiera je w `refreshCopies` przy `GET /status`.
- Stan prośby daje widok `availability.refresh_states`. Wynika on z rewizji kopii, więc import nic o prośbach nie wie.
- Zakres zależy od roli: moderator wszystko, administrator serwera tylko swoje serwery i bez TMDB.
- Wersje z nagłówków `X-Plugin-Version` i `X-Jellyfin-Version` są tylko do wyświetlania. Nie uzależniaj od nich działania.

### Wiek danych

- **Co jest nowe, a co stare, liczy tylko widok `catalog.data_ages`.** `is_new`: nikt nie pyta ponownie. `on_open`: otwarcie strony wstawia tytuł do queue z priorytetem 2, za ręcznymi prośbami. Liczby są w `catalog.data_age`.
- **`catalog.check_every(tytuł)`** mówi, co ile pyta tło. Zwykły tytuł dostaje losowy dzień po tym okresie. `catalog.plan_checks()` układa terminy od nowa i też je rozkłada.
- **Migracja, która potrzebuje nowych pól z TMDB, ustawia `vod_checks.complete = false`** i sama rozkłada `next_check_at` w czasie.
- **Limit 6 miesięcy to jedna funkcja, `catalog.tmdb_since()`.** Nie wpisuj nigdzie własnych 180 dni dla danych z TMDB. Biografia ma osobną, stałą dobę.
- **Małe zdjęcia osób** są w `catalog.person_faces`, a czyta się je przez widok `catalog.faces`. Zamawia je `POST /api/people/faces`, tylko dla osób widocznych na stronie. Pliki oznaczone jako błędne są w `catalog.wrong_photos`.

## TMDB i serwisy VOD

- Pyta tylko worker. API czyta wyniki i zapisuje decyzje administratora.
- **Każde zapytanie do TMDB musi przejść przez `TmdbLimiter`.** Kolejny wolny termin jest w bazie, więc limit 10 na 5 sekund jest wspólny dla workerów i przetrwa restart. Logotypy mają osobny limit.
- `ScanPlanner` dzieli nowe tytuły na bieżące i skany, `VodProcessor` wybiera następny, a `TmdbState` zatrzymuje pracę po błędach. Queue jest w `catalog.tmdb_queue`.
- O co pytać, mówi tylko widok `catalog.tmdb_lookups`: `tmdb:550` to film, a `tv:tmdb:1396` serial. Kraj z TMDB jest w `media.tmdb_country_codes`, a pokazywany kraj zawsze czytaj z `media.country_codes`, bo ta kolumna zna kolejność: ręczny, Jellyfin, TMDB.
- Ocenę czytaj tylko z widoku `catalog.ratings`, a pokazuj przez `<Rating />`.
- `Catalog:OptionsCacheSeconds` (domyślnie 15) mówi, jak długo replika pamięta wspólne wartości filtrów.
- Widok `catalog.vod` rozstrzyga, czy zapisany wynik jest jeszcze ważny. Czytaj stan wyłącznie z niego.
- **Każdy ekran z danymi o VOD musi mieć `<VodSource />`.** Bez podpisu JustWatch TMDB może odebrać dostęp.
- Logotypy serwisów pobiera osobna pętla `LogoWorker`, bez klucza. Każde jest w bazie raz, a przeglądarka dostaje je z `/api/vod-logos/`. Czytaj je przez widok `catalog.vod_ready_logos`, bo pilnuje limitu 6 miesięcy (`catalog.tmdb_since()`).
- Własny mock usług ustawisz workerowi zmiennymi `Tmdb__BaseUrl`, `Tmdb__ImageUrl`, `Tvdb__BaseUrl`, `Mdblist__BaseUrl`, `Wikidata__QueryUrl` i `Imdb__FileUrl` (krótki plik wymaga też `Imdb__MinRows`), tak jak w `smoke.sh`.

### TVDB

- Queue, skany i zatrzymania TMDB i TVDB obsługuje ten sam kod: `TitleProcessor`, `ScanPlanner` i `SourceState` w workerze oraz `SourceControl` w API. Różnią się tabelami, które wymienia `SourceTables`. Worker składa obie usługi w `Sources.cs`.
- Istniejące odcinki są w `catalog.episodes`. Czytaj je tylko przez widok `catalog.known_episodes`, bo zna on aktualne ID i to, czy jest klucz. Pliki porównuje z nimi `Seasons.Compare`. Na tym samym może się oprzeć zbiorczy ekran braków.
- `catalog.tvdb_settings.enabled` ustawia worker, gdy jest zapisany klucz. Token jest tylko w pamięci `TvdbClient`.
- **Każdy ekran z danymi z TVDB musi mieć `<TvdbSource />`.** To warunek darmowego klucza.

### IMDb i MDBList

- Oceny z zewnątrz są w `catalog.outside_ratings`, w skali 0-10. **Czytaj je tylko przez widok `catalog.source_ratings`**: każde źródło jest tam raz, wygrywa pobrane bezpośrednio, a oceny z MDBList znikają po 7 dniach. Zapytanie o cały katalog bierze je przez funkcję `catalog.ratings_of`, bo widok złączony wprost trwa kilka sekund. Źródła, ich skale i wagi zna `RatingSource`.
- `ImdbFile` pobiera plik najwyżej raz na dobę i podmienia oceny dopiero po przeczytaniu całego.
- `MdblistProcessor` pyta o oceny. Dzienny limit jest w `catalog.mdblist_settings`, więc jest wspólny dla workerów i przetrwa restart. Klucz jest w adresie requestu: nie używaj tu `IHttpClientFactory`, bo loguje adresy.
- Strona tytułu nie pyta MDBList. Zapisuje tylko, że ktoś czeka (`mdblist_checks.wanted_at`).
- **Każdy ekran z tymi ocenami musi mieć `<RatingCredits />`.** Wymagają tego IMDb i MDBList.

### Wikidata

- Dzieła są w `catalog.works`, a filmy i seriale z ich list w `catalog.work_items`, także te spoza katalogu. **Czytaj je tylko przez widoki `catalog.known_works` i `catalog.work_titles`**: znają zmiany moderatora, połączenia, ukryte i błędne numery.
- Źródło zapisuje `work_sources`, a moderator `work_choices` i kolumny `own_*`. Wynik liczy `catalog.build_works`. Po każdej zmianie w tych tabelach trzeba ją wywołać.
- Tytuł z katalogu jest dobierany po numerach przy odczycie (`catalog.work_media`), więc import i scalanie nie muszą nic wiedzieć o dziełach.
- **Dzieło otwiera tylko tytuł z własnego powodu** (`catalog.work_anchors`). Brakujące tytuły otwartych dzieł dodaje `catalog.add_related` z `added_by = 'work'`, a niepotrzebne usuwa `catalog.tidy_titles`. Nowe pochodzenie tytułu trzeba dopisać też w `ScanPlanner` i `MovieSearch.Facets`.
- **Zmieniasz dobór dzieł** w `WikidataClient.DescribeAsync`? Ustaw w migracji `works.complete = false` i `next_check_at = now()`. Inaczej porządki dodadzą tytuły dzieł dobranych po staremu.
- `works.repeats` (powtórka kolekcji z TMDB) liczy `catalog.mark_repeats`. Do list wszystkich dzieł używaj `catalog.all_work_titles`, a do jednego `catalog.work_titles`.
- Usługa liczy czas swojego serwera, a nie tylko zapytania. Dlatego `WikidataProcessor` pyta o wiele tytułów naraz, jednym zapytaniem na 10 sekund, a po błędzie pojedynczo.
- **Obecny adres działa według Wikidaty do czerwca 2027.** Nowy ustawisz workerowi zmienną `Wikidata__QueryUrl`.
- Wynik rankingu liczy `MovieSearch.Scores`.

## Sieci

| Sieć | Kto w niej jest | Internet |
|---|---|---|
| `data` | baza i wszystko, co z niej korzysta | nie |
| `front` | WWW i API | nie |
| `edge` | WWW i `cloudflared` | nie |
| `published` | WWW, tylko dla portu na tym komputerze | nie |
| `outbound` | worker: poczta, TMDB, TVDB, `datasets.imdbws.com`, `api.mdblist.com` i `query.wikidata.org` | tak |
| `google` | API | tylko przy `FILMODEX_API_OFFLINE=false` |
| `storage` | API i kopie: serwer S3 | tylko przy `FILMODEX_S3_OFFLINE=false` |
| `tunnel` | `cloudflared` | tak, tylko z tunelem |

**Nowe miejsce w Internecie** dopisz do `traffic` w `GET /api/admin/integrations`, do słowników i do tabeli w `docs/ADMINISTRATOR.md` i `docs/pl/ADMINISTRATOR.md`. Smoke sprawdza, że baza, API, WWW i kopie nie mają wyjścia.

## Obrazki

Plik ma nazwę ze skrótu treści i nigdy się nie zmienia. W bazie jest jego wpis (`catalog.pictures`), a tabele z obrazkami wskazują na ten wpis kluczem obcym.

- **Nowy obrazek zapisuj przez `PictureLibrary.SaveAsync`**, a potem wskaż na zwrócony skrót. Kolumna musi mieć klucz obcy do `catalog.pictures` i być w `catalog.mark_unused_pictures()`. Bez klucza sprzątanie usunie używany plik.
- **Podawaj go przez `PictureReply`**, po sprawdzeniu praw. Małe obrazki w treści odpowiedzi daje `SmallPictures`.
- **`PictureKeeper` w API** przenosi stare obrazki z bazy, sprząta i raz na dobę porównuje magazyn z bazą.
- Folder może się zawiesić na zawsze (NFS), dlatego każda operacja na nim idzie przez `WorkLane`, a w procesie kopii przez `Progress`. Nie wołaj `File` wprost.
- Kolumny `old_image` trzymają nieprzeniesione obrazki sprzed migracji 0054. Usunie je późniejsza migracja, gdy nikt nie będzie już aktualizował portalu z tak starej wersji.

## Kopia i odtworzenie

`src/Filmodex.Backup` robi kopie według ustawień z panelu, a `scripts/backup.sh` ręczne. Format jest ten sam, kopia z panelu ma dodatkowo `portal.json`. Obie odtwarza `scripts/restore.sh`. Obrazki leżą obok, we wspólnym folderze `obrazki`, a kopia ma ich listę. Kopiuje się je po bazie, a usuwa dopiero wtedy, gdy nie ma ich na żadnej liście. Proces kopii nie widzi kluczy: ich skróty zapisują w bazie API i worker. Nowa tabela trafia do kopii sama. **Jeśli przechowuje coś, co po cofnięciu w czasie nie powinno wrócić** (sesje, jednorazowe linki, kolejki), dopisz jej czyszczenie w `restore.sh`.

## Kod WWW

| Miejsce w `web/src` | Co zawiera |
|---|---|
| `skins` | skórki, każda w swoim katalogu |
| `styles/variables.css` | wspólne odstępy, rozmiary i kolory jakości oraz wartości domyślne skórek |
| `layout` | rama strony i nawigacja |
| `screens` | ekrany. Katalog, lista i film mają tu dane i logikę, a układ biorą ze skórki |
| `components` | elementy używane na wielu ekranach, w tym ikony (`Icon`), znak portalu (`Logo`), ilustracje pustych stanów (`Illustration`, `Empty`) i przewijany wiersz (`Row`) |
| `home.tsx` | części strony głównej |
| `locales` | teksty PL i EN |

### Skórki

Dane, teksty i logika są wspólne. Skórka ma swoje kolory, krój pisma, układ strony głównej, katalogu i strony filmu oraz tło logowania i strony błędu. Pozostałe ekrany mają jeden układ.

Nowa skórka to nowy katalog w `web/src/skins`. Innych plików, migracji ani API nie trzeba zmieniać:

| Plik | Co zawiera |
|---|---|
| `skin.css` | kolory i kroje w regule `[data-skin='nazwa-katalogu']`. Pominięte wartości mają domyślne w `styles/variables.css` |
| `Home.tsx`, `Catalog.tsx`, `Movie.tsx` | układ z gotowych części opisanych w `home.tsx` (`HomeView`) i `skins/index.ts` (`CatalogView`, `MovieView`) |
| `Scene.tsx` | tło logowania i strony błędu |
| `fonts` | pliki krojów pisma i ich licencja `OFL.txt` |
| `index.ts` | nazwa PL i EN, krój z licencją i układy |

- Nazwa katalogu to identyfikator zapisany przy koncie: małe litery, cyfry i myślniki, najwyżej 30 znaków. Po wydaniu jej nie zmieniaj. Nieznany identyfikator portal zastępuje domyślną skórką.
- Kolorów jakości nie zmieniaj w skórce, bo mają być wszędzie takie same.
- Element na całą szerokość strony dostaje `grid-column: full`.
- Skórkę ustawia przed pierwszym rysowaniem skrypt `/api/skin.js`. Dzięki temu nic nie miga, a CSP nie dopuszcza skryptów w HTML.

### Strona główna

Dane daje jedno zapytanie `GET /api/home`, bez pustych części. Nowa część, np. „Dokończ oglądanie”, to cztery miejsca, a skórek nie trzeba zmieniać:

1. klasa `IHomeSection` w `src/Filmodex.Api/Movies/HomeSections.cs`,
2. jej rejestracja w `AddHome` w `HomePage.cs`; kolejność rejestracji to kolejność na stronie,
3. ikona i odnośnik w `web/src/home.tsx`,
4. teksty `home.sections` w obu językach.

Podpowiedzi są osobnym polem `suggestions`, bo mają powody i stan. Rząd składa z nich `screens/Home.tsx`.

Datę „kiedy dodano” czytaj tylko z funkcji `availability.arrivals(osoba)`, a dla cudzych serwerów z `availability.arrivals_elsewhere(osoba)`.

### Aplikacja z przeglądarki (PWA)

Manifest, service worker i numer wersji dokłada przy budowaniu `web/pwa/plugin.ts`. Część działająca na stronie jest w `web/src/pwa.ts`.

- **Service worker przechowuje tylko `offline.html` i jej pliki. Nie dodawaj tam odpowiedzi API, okładek ani plików aplikacji.** Nie dotyka `/api/`. Pilnuje tego `scripts/test_pwa.sh`.
- `offline.html` nie importuje niczego z aplikacji i ma teksty w obu językach w samym HTML.
- O nowej wersji mówi `version.json`, porównywany z `<meta name="build">`. Nie zależy to od service workera, więc działa też bez HTTPS.
- Nagłówek `Cache-Control` ustawia w nginx mapa `$cache_control`. Nie dodawaj `add_header` w pojedynczym `location`, bo zniknęłyby tam wszystkie nagłówki z poziomu serwera, także CSP.
- **Service workera nie usuwa się przez skasowanie `sw.js`.** Buduj z `SERVICE_WORKER=off` (w `.env`: `FILMODEX_SERVICE_WORKER=off`), wtedy sam się wyrejestruje.
- Ikony PNG w `web/src/assets/pwa` powstały z `icon.svg`. Maskowana i ta dla iOS mają tło do krawędzi i mniejszy znak.

## Nowa migracja

Dodaj kolejny plik, np. `src/Filmodex.Migrations/Scripts/Main/0018_opis.sql`. Wykonanych plików nie zmieniaj. Uprawnienia swojej roli tabela w bazie głównej dostaje sama. Wyszukiwarce oraz rolom w bazie sekretów trzeba je nadać w migracji przez `GRANT`.

## Testy

Potrzebne są .NET SDK 10, Node.js 22, Docker i Python 3.

```
dotnet test
```

```
cd web
npm ci
npm test
npm run build
```

Test całego zestawu kontenerów. Tworzy tymczasową instalację i usuwa ją po zakończeniu, zwykłej nie dotyka:

```
scripts/smoke.sh
```

Test aplikacji z przeglądarki w prawdziwym Chromium: nagłówki, manifest, brak połączenia, zmiana wersji, wylogowanie i wycofanie service workera. Ma własne kontenery i mock API. Z podanym folderem zapisuje w nim zrzuty ekranu:

```
scripts/test_pwa.sh
```

## Mock pluginu

Utwórz w portalu kod (**Dodaj serwer**) i wstaw go zamiast `KOD`:

```
python3 tools/atrapa_pluginu.py rejestruj http://localhost:8090 KOD
python3 tools/atrapa_pluginu.py status
python3 tools/atrapa_pluginu.py sprawdz
python3 tools/atrapa_pluginu.py rotuj
python3 tools/atrapa_pluginu.py importuj --filmow 50 --bez-id 3 --okladek 20 --seriali 5
python3 tools/atrapa_pluginu.py polacz
python3 tools/atrapa_pluginu.py ulubione
```

`rotuj` i `importuj` zadziałają dopiero po zatwierdzeniu serwera w portalu. `sprawdz` wysyła celowo błędne requesty i sprawdza, czy portal je odrzuca. `polacz` podaje kod do wpisania w portalu i wysyła wymyśloną historię, a `ulubione` odbiera prośby o ulubione i je potwierdza. Mock zapisuje swój sekret w `secrets/atrapa.json`.

## Wydanie

1. `sh scripts/set-version.sh 0.10.1-beta`, ta sama wersja w `compose.yaml` i nowa część w `CHANGELOG.md`.
2. `scripts/smoke.sh` i testy.
3. Tag `v0.10.1-beta`. GitHub Actions zbuduje wtedy i opublikuje obrazy.
