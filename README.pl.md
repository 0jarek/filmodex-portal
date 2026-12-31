<p align="center"><img src="web/src/assets/icon.svg" width="96" alt=""></p>

# Filmodex Portal

Własny katalog filmów i seriali dla jednego lub wielu serwerów [Jellyfin](https://jellyfin.org). Pokazuje, co jest na serwerach, do których masz dostęp, w jakiej jakości i z jakim dźwiękiem, a także w których serwisach VOD można to obejrzeć.

*[English version](README.md)*

> **0.10 beta.** Portal działa i ma automatyczne testy, ale jest młody. Rób kopie zapasowe i [zgłaszaj błędy](https://github.com/0jarek/filmodex-portal/issues).

<p align="center">
<img src="docs/images/movies.webp" width="38%" alt="Lista filmów">
<img src="docs/images/title.webp" width="42%" alt="Strona filmu">
<img src="docs/images/phone.webp" width="16%" alt="Telefon">
</p>

*Na zrzutach jest zmyślona biblioteka.*

## Co potrafi

- **Jeden katalog dla wielu serwerów.** Każdy widzi tylko serwery, do których ma przypisanie. Kopie tego samego tytułu są razem, z rozdzielczością, HDR, ścieżkami dźwięku i napisami.
- **Wyszukiwanie własnymi słowami,** na przykład „komedia francuska po 2010”, i filtry: kraj, gatunek, rok, język, jakość, serwis VOD i inne.
- **Gdzie obejrzeć:** na Twoich serwerach i w serwisach VOD w Twoim kraju.
- **Oceny** z TMDB, IMDb i innych serwisów, ranking oraz oceny osób z Twojego portalu.
- **Historia oglądania i ulubione** z Jellyfina, dla osób, które połączą konto.
- **Podpowiedzi** z powodem, grupy, wspólny wybór filmu i głosowania.
- **Kalendarz premier,** śledzenie, prośby o tytuły, własne listy i powiadomienia.
- **Dla administratorów:** statystyki, moderacja, brakujące odcinki, duplikaty, podejrzane pliki, automatyczne kopie z rotacją, zaproszenia, role, passkeys i drugi krok logowania.
- **Trzy wyglądy,** język polski i angielski oraz instalacja jako aplikacja z przeglądarki.

Portal potrzebuje [pluginu Filmodex](https://github.com/0jarek/filmodex-plugin) w Jellyfinie. To plugin łączy się z portalem, nigdy odwrotnie, więc Jellyfin nie musi być dostępny z Internetu.

## Instalacja

Potrzebujesz komputera z Linuksem (amd64) i co najmniej 4 GB pamięci, [Dockera](https://docs.docker.com/engine/install/) z Docker Compose oraz Gita. Gotowe obrazy są pobierane, niczego się nie buduje.

```
git clone https://github.com/0jarek/filmodex-portal.git
cd filmodex-portal
sh scripts/init-secrets.sh
docker compose up -d --wait
```

Potem otwórz na tym samym komputerze http://localhost:8090. Kod do utworzenia pierwszego administratora jest w `secrets/setup_code`.

`init-secrets.sh` tworzy losowe hasła i klucze. Bez nich portal nie wystartuje, więc wklejenie samego `compose.yaml` do panelu kontenerów nie wystarczy. **Od razu skopiuj klucze w bezpieczne miejsce**: bez nich nie odtworzysz żadnej kopii.

Co dalej:

1. [Ustaw kopie zapasowe](docs/pl/INSTALACJA.md#kopia-zapasowa).
2. [Nadaj portalowi adres `https://`](docs/pl/INSTALACJA.md#udostępnienie-w-internecie-przez-cloudflare-tunnel). Bez niego plugin połączy się z innego komputera dopiero wtedy, gdy zaakceptujesz ryzyko w jego ustawieniach.
3. [Zainstaluj plugin](https://github.com/0jarek/filmodex-plugin) i [podłącz serwer](docs/pl/ADMINISTRATOR.md#podłączenie-serwera-jellyfin).

Zaczynasz od pustego komputera? [Ta instrukcja](docs/pl/NOWY-SERWER.md) prowadzi krok po kroku, od instalacji Debiana.

### Aktualizacja

```
sh scripts/backup.sh
git pull
sh scripts/init-secrets.sh
docker compose up -d --wait
```

Powrót do poprzedniej wersji opisuje [instrukcja instalacji](docs/pl/INSTALACJA.md#aktualizacja).

## Dokumentacja

| | |
|---|---|
| [Instalacja](docs/pl/INSTALACJA.md) | pierwsze uruchomienie, ustawienia, kopie, aktualizacje, Cloudflare Tunnel |
| [Nowy komputer krok po kroku](docs/pl/NOWY-SERWER.md) | Debian, Docker, udział na kopie, tunel |
| [Podręcznik administratora](docs/pl/ADMINISTRATOR.md) | serwery, osoby, moderacja, źródła danych, poczta |
| [Podręcznik użytkownika](docs/pl/UZYTKOWNIK.md) | wyszukiwanie, listy, kalendarz, grupy, łączenie konta |
| [Dla programistów](docs/pl/PROGRAMOWANIE.md) | budowa, zasady w kodzie, budowanie i testy |
| [API pluginu](openapi/plugin-v1.yaml) | opis OpenAPI |
| [Lista zmian](CHANGELOG.md) | co się zmieniło (po angielsku) |

## Prywatność i bezpieczeństwo

- Wszystko zostaje na Twoim komputerze. Nie ma telemetrii.
- Domyślnie z Internetem łączy się tylko jeden kontener, worker. [Pełna lista adresów](docs/pl/ADMINISTRATOR.md#połączenia-z-internetem) jest w podręczniku.
- Baza nie ma dostępu do Internetu, a każdy kontener ma tylko te hasła, których potrzebuje.
- Polityka prywatności, opis ciasteczek i regulamin są gotowe do zmiany. Nie ma ciasteczek reklamowych ani śledzących.
- Historia oglądania, lista „Chcę obejrzeć” i podpowiedzi są prywatne, także wobec administratorów.

Znasz lukę w zabezpieczeniach? Zobacz [SECURITY.md](SECURITY.md).

## Źródła danych

Portal używa API TMDB, ale nie jest przez TMDB popierany ani certyfikowany. Dostępność w serwisach VOD pochodzi z JustWatch przez TMDB. Pozostałe źródła, do wyboru, to TheTVDB, IMDb, MDBList i Wikidata. Wpisujesz własne klucze i akceptujesz warunki tych usług. Filmodex nie jest związany z Jellyfinem ani z żadną z nich.

## Licencja

[AGPL-3.0](LICENSE). Licencje krojów pisma i logotypów wymienia [THIRD-PARTY.md](THIRD-PARTY.md).
