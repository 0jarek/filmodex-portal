# Instalacja Filmodexu

Po tej instalacji portal działa na Twoim komputerze. Udostępnienie go w Internecie jest osobnym, dobrowolnym krokiem na końcu.

*English version: [../INSTALLATION.md](../INSTALLATION.md)*

**Zaczynasz od pustego komputera?** Opis krok po kroku, od instalacji Debiana, jest w [NOWY-SERWER.md](NOWY-SERWER.md).

## Czego potrzebujesz

- komputera z Linuksem, z co najmniej 4 GB pamięci,
- Dockera z dodatkiem Docker Compose (instrukcja: https://docs.docker.com/engine/install/),
- Gita.

Komputer musi mieć procesor Intel lub AMD (amd64). Gotowych obrazów dla ARM jeszcze nie ma.

Pobierz portal i wejdź do jego folderu. Wszystkie polecenia z tego opisu wpisuj właśnie tam:

```
git clone https://github.com/0jarek/filmodex-portal.git
cd filmodex-portal
```

Sprawdź, czy Docker działa. Powinien pokazać się numer wersji 2 lub wyższy:

```
docker compose version
```

Jeśli Docker odpowiada `permission denied`, Twoje konto nie ma do niego dostępu. Opis: https://docs.docker.com/engine/install/linux-postinstall/

## Pierwsze uruchomienie

1. Utwórz hasła i klucze. Powstaną losowo w folderze `secrets`:

   ```
   sh scripts/init-secrets.sh
   ```

2. Uruchom portal. Za pierwszym razem trwa to najdłużej, bo Docker pobiera obrazy:

   ```
   docker compose up -d --wait
   ```

   Błąd `port is already allocated`? Zobacz **Inny port**. Błąd `Pool overlaps`? Zobacz **Zajęty adres sieci**.

3. Otwórz w przeglądarce na tym samym komputerze adres http://localhost:8090
4. Utwórz konto administratora. Opis jest w [ADMINISTRATOR.md](ADMINISTRATOR.md).
5. Zrób kopię kluczy i włącz automatyczne kopie. Opis jest niżej, w **Kopii zapasowej**.

Portal jest dostępny tylko z tego komputera. To celowe.

## Codzienna obsługa

| Co chcesz zrobić | Polecenie |
|---|---|
| Sprawdzić, czy działa (powinno być `healthy`) | `docker compose ps` |
| Zobaczyć ostatnie komunikaty | `docker compose logs --tail 50` |
| Zatrzymać, dane zostają | `docker compose down` |
| Uruchomić ponownie | `docker compose up -d --wait` |

**Uwaga:** `docker compose down -v` usuwa także całą bazę danych.

## Ustawienia w pliku `.env`

Ustawienia wpisuje się do pliku o nazwie `.env` w folderze `filmodex-portal`, po jednym w linii. Na początku go nie ma, utwórz go w dowolnym edytorze tekstu. Po każdej zmianie wpisz `docker compose up -d --wait`.

### Inny port

```
FILMODEX_PORT=8095
```

Portal otworzysz wtedy pod adresem http://localhost:8095

### Zajęty adres sieci

Gdy przy starcie pojawia się błąd `Pool overlaps with other one on this address space`, wybierz inne początki adresów. Muszą się od siebie różnić:

```
FILMODEX_FRONT_PREFIX=172.30.93
FILMODEX_EDGE_PREFIX=172.30.94
```

### Adres portalu

Portal musi znać adres, pod którym otwierają go ludzie. Od niego zależą linki w poczcie, passkeys i logowanie przez Google. Bez ustawienia jest to `http://localhost` z portem portalu.

**Wchodź przez `localhost`, a nie `127.0.0.1`.** Hasło zadziała w obu miejscach, ale pod numerem IP przeglądarka nie pozwala użyć passkey.

Zmienisz go linią `FILMODEX_PUBLIC_URL`, zwykle przy udostępnianiu portalu w Internecie. **Gdy ktoś już używa portalu, pamiętaj:**

- **Passkeys przestaną działać**, jeśli zmieni się nazwa (część między `://` a portem). Każdy musi zalogować się hasłem i kodem z aplikacji lub kodem odzyskiwania, usunąć stary passkey i dodać nowy. Powrót do starej nazwy przywraca stare passkeys.
- **Google:** w Google Cloud dopisz nowy adres powrotu. Zobaczysz go w **Ustawieniach**, w **Logowaniu przez Google**.
- **Linki** z wcześniejszych wiadomości prowadzą pod stary adres, a wszyscy muszą zalogować się od nowa.

## Gdzie portal trzyma obrazki

Okładki, plakaty, zdjęcia osób, logotypy i avatary są w plikach, a nie w bazie. **Bez żadnych ustawień** trafiają do wolumenu Dockera na tym komputerze i nie trzeba nic robić. Przy 10 000 okładek zajmują około 1 GB.

Miejsce wybierz najlepiej przed pierwszym uruchomieniem. Zmianę na działającym portalu opisuje [ADMINISTRATOR.md](ADMINISTRATOR.md), **Obrazki**.

**Własny folder**, na przykład na innym dysku. Utwórz go i oddaj sobie:

```
sudo mkdir -p /mnt/dysk/filmodex-obrazki
sudo chown "$(id -u):$(id -g)" /mnt/dysk/filmodex-obrazki
chmod 750 /mnt/dysk/filmodex-obrazki
```

W pliku `.env` wpisz folder i numery z poleceń `id -u` oraz `id -g`. Te same numery muszą być w `FILMODEX_BACKUP_USER`, bo inaczej kopie nie odczytają obrazków:

```
FILMODEX_PICTURES_DIR=/mnt/dysk/filmodex-obrazki
FILMODEX_PICTURES_USER=1000:1000
```

**Udział NFS** działa tak samo. Zamontuj go tak, jak opisuje **Gdzie trzymać kopie**, z opcjami `nofail` i `softerr`. Gdy udział zniknie, portal działa dalej, a zamiast okładek pokazuje zastępczą grafikę. **Kontenerów nie da się jednak uruchomić, dopóki zamontowany udział nie odpowiada.** Jeśli NAS długo nie wraca, odłącz udział poleceniem `sudo umount -l /mnt/folder` i wpisz `docker compose up -d --wait`.

**Serwer S3**, także w sieci domowej. Utwórz na nim prywatny bucket tylko dla portalu i klucze z prawem do listy, odczytu, zapisu i usuwania w tym buckecie. Potem:

1. Wpisz klucze do plików `secrets/s3_access_key` i `secrets/s3_secret_key`. Pliki tworzy `sh scripts/init-secrets.sh`.
2. Dopisz do `.env`:

   ```
   FILMODEX_PICTURES=s3
   FILMODEX_S3_URL=http://192.168.1.20:9000
   FILMODEX_S3_BUCKET=filmodex
   FILMODEX_S3_OFFLINE=false
   ```

   Gdy serwer używa innego regionu niż `us-east-1`, dodaj też `FILMODEX_S3_REGION`.

- **`FILMODEX_S3_OFFLINE=false` pozwala API i kopiom wyjść poza sieci kontenerów.** Bez tego nie dosięgną serwera S3.
- Adres z `http://` nie jest szyfrowany. Używaj go tylko w sieci domowej.
- Przeglądarka nigdy nie łączy się z S3. Obrazki podaje portal, tylko zalogowanym.

Gdy coś jest źle wpisane, portal się nie uruchomi. Powód pokaże `docker compose logs --tail 20 api`.

## Kopia zapasowa

**Potrzebujesz dwóch rzeczy, trzymanych osobno.** Pilnuj też samej kopii bazy: są w niej adresy e-mail i listy użytkowników. Razem z kluczami pozwala odczytać również zapisane hasło poczty i sekrety serwerów.

1. **Klucze i ustawienia, raz.** Skopiuj te pliki w bezpieczne miejsce poza tym komputerem, na przykład do menedżera haseł:

   - `secrets/api_encryption_keys`
   - `secrets/worker_encryption_key`
   - `.env`, jeśli istnieje

   Bez dwóch pierwszych **kopii bazy nie da się odtworzyć**. Reszty folderu `secrets` nie trzeba kopiować, bo da się ją utworzyć od nowa.

2. **Bazy i obrazki, automatycznie.** Portal sam robi kopie, sprawdza je i usuwa stare. Wskaż mu miejsce, a potem włącz kopie w panelu.

### Gdzie trzymać kopie

Najlepiej na innym dysku niż portal. Bez żadnych ustawień kopie trafiają do folderu `backup` w folderze `filmodex-portal`. To chroni przed pomyłką, ale nie przed awarią dysku.

Miejsce ustawia się w pliku `.env`, a nie w panelu. Numery w drugiej linii pokażą polecenia `id -u` i `id -g`:

```
FILMODEX_BACKUP_DIR=/mnt/kopie
FILMODEX_BACKUP_USER=1000:1000
```

Potem wpisz `docker compose up -d --wait`.

Poniższe przykłady używają folderu `/mnt/kopie`. Utwórz go raz: `sudo mkdir -p /mnt/kopie`. Linie do pliku `/etc/fstab` dopisz przez `sudo nano /etc/fstab`, a potem wpisz `sudo systemctl daemon-reload` i `sudo mount /mnt/kopie`.

**Zwykły folder.** Musi należeć do Ciebie:

```
sudo chown "$(id -u):$(id -g)" /mnt/kopie
chmod 700 /mnt/kopie
```

**Inny dysk.** Numer UUID dysku pokaże `lsblk -f`. Dysk z systemem ext4:

```
UUID=wpisz-numer  /mnt/kopie  ext4  defaults,nofail  0  2
```

Po zamontowaniu wykonaj dwa polecenia z przykładu **Zwykły folder**. Dysk z Windowsa (exFAT lub NTFS) nie zna uprawnień Linuksa, więc właściciela podaje się od razu. Dla NTFS wpisz `ntfs3` zamiast `exfat`:

```
UUID=wpisz-numer  /mnt/kopie  exfat  nofail,uid=1000,gid=1000,umask=077  0  0
```

**Udział NFS**, na przykład z NAS-a. Na NAS-ie daj temu komputerowi prawo zapisu, a folder oddaj użytkownikowi o numerze z `FILMODEX_BACKUP_USER`:

```
192.168.1.20:/volume1/filmodex  /mnt/kopie  nfs  nofail,_netdev,softerr,timeo=100,retrans=3  0  0
```

Opcja `softerr` sprawia, że po utracie sieci kopia szybko kończy się błędem. Bez niej portal przerywa kopię po 10 minutach bez postępu.

**Udział SMB (Windows, Samba, NAS).** Zainstaluj pakiet `cifs-utils`. Hasło trzymaj w pliku poza folderem `portal`, żeby nie trafiło do Gita ani do kopii. Utwórz go poleceniem `sudo nano /etc/filmodex-smb`:

```
username=kopie
password=hasło-do-udziału
```

```
sudo chmod 600 /etc/filmodex-smb
```

Linia do `/etc/fstab`:

```
//192.168.1.20/filmodex  /mnt/kopie  cifs  nofail,_netdev,soft,credentials=/etc/filmodex-smb,uid=1000,gid=1000,file_mode=0600,dir_mode=0700  0  0
```

Udział SMB nie zna uprawnień Linuksa, dlatego właściciela i prawa podaje się w tej linii. O tym, kto widzi kopie na samym NAS-ie, decydują ustawienia NAS-a.

### Włączenie w panelu

1. Otwórz **Ustawienia**, a potem **Kopie zapasowe**.
2. Porównaj wolne miejsce z tym, które ma Twój dysk, i wybierz **Użyj tego folderu**.
3. Wybierz **Zrób kopię teraz** i poczekaj na stan **Sprawdzona**.
4. Ustaw harmonogram, zaznacz **Rób kopie automatycznie** i zapisz.

Zasady i ostrzeżenia opisuje [ADMINISTRATOR.md](ADMINISTRATOR.md), **Kopie zapasowe**.

### Co jest w folderze kopii

- `filmodex-RRRRMMDD-GGMMSS`: jedna kopia obu baz z listą jej obrazków w pliku `obrazki.sha256`.
- `obrazki`: obrazki wszystkich kopii, każdy zapisany raz. Następna kopia dokłada tylko nowe. Portal usuwa z niego te, których nie potrzebuje już żadna kopia.

**Gdy przenosisz kopię w inne miejsce, zabierz też folder `obrazki`** i połóż go obok. Sama kopia bazy wystarczy do odtworzenia danych, ale bez obrazków.

### Kopia ręczna

To polecenie robi kopię od razu, także wtedy, gdy panel nie działa:

```
sh scripts/backup.sh
```

Skrypt zostawia 14 ostatnich własnych kopii, a inną liczbę ustawisz linią `FILMODEX_BACKUP_KEEP=30`. Kopii z panelu nie usuwa, a panel nie usuwa kopii skryptu. Obie odtwarza się tak samo.

## Odtworzenie z kopii

**Na tym samym komputerze:** wybierz folder z kopią, automatyczną albo ręczną, i wpisz jego pełną nazwę. Portal zapyta o zgodę i najpierw zapisze kopię obecnych danych:

```
sh scripts/restore.sh backup/filmodex-20261226-030000
```

**Na nowym komputerze:**

1. Wykonaj **Czego potrzebujesz**, ale jeszcze nie uruchamiaj portalu.
2. Utwórz folder i wstaw do niego zapisane pliki `api_encryption_keys` i `worker_encryption_key`:

   ```
   mkdir secrets
   ```

3. Wstaw swój plik `.env`, folder z kopią i leżący obok niego folder `obrazki`, a potem wpisz:

   ```
   sh scripts/init-secrets.sh
   docker compose pull
   sh scripts/restore.sh backup/filmodex-20261226-030000
   ```

Po odtworzeniu:

- Obrazki wracają do miejsca ustawionego w `.env`, także innego niż to, z którego powstała kopia. Kopie z wcześniejszych wersji portalu też działają: obrazki są w ich bazie, a portal sam przeniesie je do plików.
- Gdy skrypt pisze, że obrazki nie zostały odtworzone, sprawdź miejsce na obrazki i uruchom podane polecenie `scripts/pictures.sh restore`. Danych nie trzeba odtwarzać drugi raz.
- Wszyscy logują się ponownie. Hasła i drugi krok są takie jak w dniu kopii.
- Harmonogram kopii i potwierdzenie folderu są takie jak w dniu kopii. Sprawdź je w panelu.
- Serwery Jellyfin połączą się same i wyślą wszystkie filmy od nowa. Tylko serwer podłączony lub ponownie podłączony po dniu kopii trzeba podłączyć jeszcze raz.
- **Konta usunięte po dniu kopii wrócą.** Trzeba usunąć je ponownie.
- Jeśli obecna baza jest uszkodzona i kopia przed odtworzeniem się nie udaje, dodaj na końcu polecenia `--bez-kopii`.
- Gdy skrypt pisze, że baza nie odpowiedziała albo że nie wiadomo, czy są w niej dane, niczego jeszcze nie zmienił. Uruchom go ponownie. Opcji `--bez-kopii` użyj dopiero, gdy na pewno nie potrzebujesz obecnych danych.

## Aktualizacja

Najpierw przeczytaj [listę zmian](../../CHANGELOG.md). Potem zrób kopię, pobierz nową wersję i ją uruchom:

```
sh scripts/backup.sh
git describe --tags
git pull
sh scripts/init-secrets.sh
docker compose up -d --wait
```

Zapisz wersję, którą pokaże `git describe`. Możesz do niej wrócić. `init-secrets.sh` dopisuje tylko brakujące klucze. Foldery `secrets` i `backup` oraz plik `.env` zostają bez zmian.

Przy przejściu na wersję, która trzyma obrazki poza bazą:

- **Najpierw uruchom `sh scripts/init-secrets.sh`.** Bez nowych, pustych plików na klucze S3 portal się nie uruchomi.
- Obrazki przenoszą się same w tle. Przy 10 000 okładek trwa to kilka minut, a portal działa normalnie. Postęp widać w **Kopiach zapasowych**, a baza zmniejsza się na końcu.
- Na czas przenoszenia potrzeba tyle wolnego miejsca, ile zajmują obrazki.

Zmiany w strukturze bazy wykonają się same.

### Miejsce na dysku po aktualizacji

Po każdej aktualizacji zostają obrazy poprzedniej wersji. Gdy nowa działa, wypisz je i usuń stare po nazwie:

```
docker images 'ghcr.io/0jarek/filmodex-portal-*'
docker image rm ghcr.io/0jarek/filmodex-portal-api:stara-wersja
```

Obrazu, który jest w użyciu, Docker nie usunie. Wolne miejsce sprawdzisz poleceniem `df -h /`.

**Nie używaj `docker system prune`.** To polecenie usuwa też zatrzymane kontenery i obrazy innych programów na tym komputerze.

### Komunikat „network has active endpoints”

Pojawia się, gdy do sieci portalu podłączony jest kontener spoza tego projektu, np. własny serwer proxy. Docker nie może wtedy wymienić sieci.

1. Sprawdź nazwę tego kontenera: `docker network inspect filmodex_front` pokaże go w części `Containers`.
2. Odłącz go, wpisując jego nazwę: `docker network disconnect filmodex_front nazwa-kontenera`
3. Uruchom portal od nowa:

   ```
   docker compose down
   docker compose up -d --wait
   ```

4. Jeśli kontener ma dalej działać z portalem, podłącz go ponownie: `docker network connect filmodex_front nazwa-kontenera`

Polecenie `docker compose down` nie usuwa danych. Nie dopisuj do niego `-v`, bo to usunęłoby bazę. Gdy komunikat wymienia inną sieć, użyj jej nazwy zamiast `filmodex_front`.

### Aktualizacja się nie udała

Wróć do poprzedniej wersji, a danych do kopii sprzed aktualizacji. Wpisz nazwę kopii, którą pokazał `backup.sh`:

```
git checkout v0.10.0-beta
docker compose pull
sh scripts/restore.sh backup/filmodex-20261226-030000
```

Zamiast `v0.10.0-beta` wpisz zapisaną wersję. Zmiany zrobione w portalu po kopii przepadną. Przed następną aktualizacją wpisz `git checkout main`.

## Udostępnienie w Internecie przez Cloudflare Tunnel

Dzięki tunelowi portal ma adres `https://`, a na routerze nie otwierasz żadnych portów. Potrzebujesz konta w Cloudflare i domeny, którą ono obsługuje.

**Zanim zaczniesz:**

- Utwórz własne konto głównego administratora i wyłącz konto testowe. Opis: [ADMINISTRATOR.md](ADMINISTRATOR.md), **Testowy administrator**.
- Włącz drugi krok logowania na swoim koncie.
- Zrób kopię zapasową.

**Kroki:**

1. W panelu Cloudflare otwórz **Networking**, **Tunnels**, wybierz **Create a tunnel** i skopiuj jego token (długi ciąg znaków z polecenia instalacji). Samego polecenia nie uruchamiaj.
2. Wklej token do pliku `secrets/tunnel_token`. Nic więcej w nim nie wpisuj.
3. W tym tunelu otwórz **Routes**, **Add route**, **Published application**. Podaj publiczną nazwę, na przykład `filmy.example.org`, a w **Service URL** wpisz `http://web:8080`.
4. W pliku `.env` wpisz swój adres i włącz tunel:

   ```
   FILMODEX_PUBLIC_URL=https://filmy.example.org
   COMPOSE_PROFILES=tunnel
   ```

5. Uruchom:

   ```
   docker compose up -d --wait
   ```

6. Otwórz swój adres w przeglądarce, najlepiej w telefonie bez Wi-Fi.

Jeśli zobaczysz błąd 503, brakuje linii `FILMODEX_PUBLIC_URL` albo adres nie zaczyna się od `https://`. Inne błędy pokaże `docker compose logs cloudflared`.

**Pluginy Jellyfin** też mogą łączyć się przez ten adres. Nie włączaj dla niego w Cloudflare dodatkowego logowania ani sprawdzania przeglądarki, bo plugin ich nie przejdzie.

**Wyłączenie tunelu:** wpisz `docker compose stop cloudflared`, potem usuń obie linie z `.env` i wpisz `docker compose up -d --wait`.

## Folder `secrets`

- Nikomu go nie wysyłaj i nie umieszczaj w Internecie.
- Nie zmieniaj uprawnień folderu. Same pliki są czytelne dla wszystkich, bo muszą je odczytać kontenery, ale do folderu wejdzie tylko jego właściciel.
- **`api_encryption_keys`:** bez niego każdy serwer Jellyfin trzeba podłączyć ponownie, przestaną też działać kody z aplikacji i logowanie przez Google. Kody odzyskiwania i passkeys zadziałają.
- **`worker_encryption_key`:** bez niego trzeba ponownie wpisać hasło poczty oraz klucze TMDB, TVDB i MDBList.
- **`db_superuser`:** nie usuwaj. To hasło administratora bazy, ustawiane tylko przy pierwszym uruchomieniu.

Hasło jednej z pozostałych ról bazy wymienisz tak (przykład dla `db_catalog`):

```
rm secrets/db_catalog
sh scripts/init-secrets.sh
docker compose up -d --force-recreate --wait
```
