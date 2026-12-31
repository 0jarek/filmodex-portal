# Nowy komputer na portal, krok po kroku

Od pustego dysku do działającego portalu na osobnym komputerze z Debianem 13. Jellyfin może działać na innej maszynie, na przykład w TrueNAS.

*English version: [../NEW-SERVER.md](../NEW-SERVER.md)*

Zajmie to godzinę lub dwie, z czego większość to czekanie. Potrzebujesz:

- komputera z co najmniej 4 GB pamięci i dyskiem SSD (na około 10 000 tytułów wystarczy 64 GB),
- pendrive'a, a na czas instalacji także monitora i klawiatury,
- drugiego komputera w tej samej sieci, z którego będziesz wpisywać polecenia,
- domeny obsługiwanej przez Cloudflare, bo bez adresu `https://` plugin z innej maszyny się nie połączy.

W przykładach nowy komputer ma adres `192.168.1.30`, TrueNAS `192.168.1.20`, a Twoje konto nazywa się `jan`. Wpisuj własne.

## 1. Debian

1. Na stronie https://www.debian.org/distrib/netinst w części **Small CDs or USB sticks** wybierz **amd64** i nagraj pobrany plik na pendrive'a.
2. Uruchom nowy komputer z pendrive'a i przejdź instalację. **Cały dysk zostanie skasowany.** Ważne są trzy ekrany:
   - **Hasło administratora (root): zostaw puste.** Wtedy Twoje konto dostanie polecenie `sudo`.
   - **Partycjonowanie:** cały dysk, wszystko na jednej partycji.
   - **Wybór oprogramowania:** zaznacz tylko **SSH server** i **standard system utilities**. Środowisko graficzne odznacz.
3. W routerze przypisz temu komputerowi stały adres. **Nie otwieraj w routerze żadnych portów**, tunel ich nie potrzebuje.
4. Jeśli BIOS ma taką opcję, ustaw włączanie komputera po powrocie zasilania.

Od teraz monitor nie jest potrzebny. Na drugim komputerze otwórz terminal (w Windows: PowerShell) i zaloguj się:

```
ssh jan@192.168.1.30
```

Wszystkie dalsze polecenia wpisuj w tym oknie, chyba że napisano inaczej. Zaktualizuj system i doinstaluj potrzebne programy:

```
sudo apt update
sudo apt full-upgrade
sudo apt install git curl ca-certificates nfs-common
```

Sprawdź zegar. W wyniku `timedatectl` ma być `System clock synchronized: yes`. Portal odrzuca dane z pluginu, gdy zegary obu maszyn różnią się o ponad 5 minut.

## 2. Docker

Z oficjalnego repozytorium Dockera, bo wersja z Debiana jest starsza. Wklej w całości:

```
sudo install -m 0755 -d /etc/apt/keyrings
sudo curl -fsSL https://download.docker.com/linux/debian/gpg -o /etc/apt/keyrings/docker.asc
sudo chmod a+r /etc/apt/keyrings/docker.asc
sudo tee /etc/apt/sources.list.d/docker.sources <<EOF
Types: deb
URIs: https://download.docker.com/linux/debian
Suites: $(. /etc/os-release && echo "$VERSION_CODENAME")
Components: stable
Architectures: $(dpkg --print-architecture)
Signed-By: /etc/apt/keyrings/docker.asc
EOF
sudo apt update
sudo apt install docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
```

Pozwól swojemu kontu używać Dockera. **To konto ma odtąd pełną władzę nad komputerem**, tak jak administrator:

```
sudo usermod -aG docker $USER
exit
```

Zaloguj się ponownie przez `ssh` i sprawdź. Pierwsze polecenie ma pokazać wersję 2 lub wyższą, a drugie napis `Hello from Docker!`:

```
docker compose version
docker run --rm hello-world
```

Docker sam startuje razem z komputerem.

**Zapora `ufw` nie chroni portów otwartych przez Dockera.** Portal otwiera swój port tylko dla tego komputera, więc nic nie trzeba robić. Pamiętaj o tym przy innych programach w Dockerze.

## 3. Pobranie Filmodexu

```
sudo mkdir -p /opt/filmodex-portal
sudo chown $USER: /opt/filmodex-portal
git clone https://github.com/0jarek/filmodex-portal.git /opt/filmodex-portal
cd /opt/filmodex-portal
```

## 4. Miejsce na kopie w TrueNAS

Możesz to zrobić także później. **Nie odkładaj tego na długo**, bo kopie na tym samym dysku nie chronią przed jego awarią.

**W TrueNAS:**

1. Utwórz osobny dataset, na przykład `filmodex-kopie`. Nie udostępniaj całej puli.
2. Otwórz **Shares**, a przy **Unix (NFS) Shares** wybierz **Add** i wskaż ten dataset.
3. W polu **Hosts** wpisz adres nowego komputera, `192.168.1.30`. Puste pole wpuszcza wszystkich.
4. W **Advanced Options** ustaw **Mapall User** i **Mapall Group** na konto, do którego należy dataset i które może w nim zapisywać.
5. W **System**, **Services** włącz **NFS** i jego automatyczny start.

Nazwy pochodzą z dokumentacji TrueNAS i w Twojej wersji mogą być trochę inne.

**Na nowym komputerze** otwórz `sudo nano /etc/fstab` i dopisz na końcu jedną linię (adres i ścieżka z TrueNAS):

```
192.168.1.20:/mnt/pula/filmodex-kopie  /mnt/kopie  nfs  nofail,_netdev,softerr,timeo=100,retrans=3  0  0
```

Zapisz (Ctrl+O, Enter, Ctrl+X) i sprawdź, czy można tam pisać:

```
sudo mkdir -p /mnt/kopie
sudo systemctl daemon-reload
sudo mount /mnt/kopie
touch /mnt/kopie/proba && rm /mnt/kopie/proba && echo działa
```

`Permission denied` oznacza, że w TrueNAS trzeba poprawić punkt 4 albo prawa do datasetu.

Na koniec wskaż ten folder portalowi. W `/opt/filmodex-portal` utwórz plik poleceniem `nano .env`:

```
FILMODEX_BACKUP_DIR=/mnt/kopie
FILMODEX_BACKUP_USER=1000:1000
```

Numery w drugiej linii pokażą polecenia `id -u` i `id -g`.

**Gdy TrueNAS zniknie w trakcie kopii**, na przykład przy restarcie, portal działa dalej, a kopia kończy się błędem po powrocie udziału. Jeśli udział nie wraca, portal przerywa kopię po 10 minutach bez postępu i ostrzega w panelu.

**Obrazki** (okładki, zdjęcia) są domyślnie na dysku tego komputera i trafiają do kopii. Można je też trzymać w TrueNAS, przez NFS albo S3. Opis: [INSTALACJA.md](INSTALACJA.md#gdzie-portal-trzyma-obrazki). Portal czyta je wtedy przez sieć, a TrueNAS musi działać, żeby było je widać.

## 5. Pierwsze uruchomienie

```
cd /opt/filmodex-portal
sh scripts/init-secrets.sh
docker compose up -d --wait
```

Pierwszy start trwa kilka minut, bo Docker pobiera obrazy. **Przenosisz portal ze starego komputera?** Zamiast tego kroku wykonaj **Odtworzenie z kopii**, **Na nowym komputerze** z [INSTALACJA.md](INSTALACJA.md#odtworzenie-z-kopii).

Portal odpowiada na razie tylko na samym nowym komputerze. Żeby go zobaczyć u siebie, **na drugim komputerze** otwórz nowe okno terminala i zostaw je otwarte:

```
ssh -L 8090:localhost:8090 jan@192.168.1.30
```

Teraz w przeglądarce na drugim komputerze działa http://localhost:8090.

1. Utwórz konto głównego administratora. Potrzebny kod pokaże `cat secrets/setup_code`.
2. Włącz drugi krok logowania na stronie swojego konta.
3. Skopiuj poza ten komputer, najlepiej do menedżera haseł, pliki `secrets/api_encryption_keys`, `secrets/worker_encryption_key` i `.env`. **Bez dwóch pierwszych nie odtworzysz żadnej kopii.**
4. W **Ustawieniach**, **Kopiach zapasowych** potwierdź folder, wybierz **Zrób kopię teraz**, poczekaj na stan **Sprawdzona** i włącz harmonogram.

## 6. Cloudflare Tunnel

1. W panelu Cloudflare otwórz **Networking**, **Tunnels** i wybierz **Create a tunnel**. Wpisz nazwę i potwierdź.
2. Cloudflare pokaże polecenie instalacji. **Nie uruchamiaj go.** Skopiuj z niego tylko token, czyli długi ciąg znaków.
3. Wklej token do pliku `nano secrets/tunnel_token`. Nic więcej w nim nie wpisuj.
4. Dopisz do `.env` swój adres:

   ```
   FILMODEX_PUBLIC_URL=https://filmy.example.org
   COMPOSE_PROFILES=tunnel
   ```

5. Uruchom: `docker compose up -d --wait`
6. W Cloudflare otwórz ten tunel, a w nim **Routes**, **Add route**, **Published application**. Wybierz domenę i nazwę, a w **Service URL** wpisz `http://web:8080`.
7. Otwórz swój adres w telefonie bez Wi-Fi.

Tunel łączy się z Cloudflare przez port 7844. Jeśli Twoja sieć blokuje ruch wychodzący, przepuść go. Nie włączaj dla tego adresu dodatkowego logowania ani sprawdzania przeglądarki, bo plugin ich nie przejdzie. Błędy opisuje [INSTALACJA.md](INSTALACJA.md#udostępnienie-w-internecie-przez-cloudflare-tunnel).

## 7. Jellyfin

Zainstaluj plugin według jego [instrukcji](https://github.com/0jarek/filmodex-plugin/blob/main/README.pl.md) i podaj mu adres `https://`. Połączenie opisuje [podręcznik administratora](ADMINISTRATOR.md#podłączenie-serwera-jellyfin).

### Duża biblioteka: czego się spodziewać

Próba na zmyślonych danych: 9000 filmów i 1000 seriali po 40 odcinków. Twoje czasy będą inne, bo zależą od komputera i łącza.

| Etap | Ile trwał |
|---|---|
| Lista filmów i odcinków w katalogu | 1 minuta |
| Okładki | 42 minuty, a dłużej, gdy Jellyfin wysyła przez wolne łącze |
| Dane z TMDB dla całego katalogu | co najmniej 1,5–2 godziny (wyliczone z limitu tempa, w sposobie **Normalnie**) |
| Miejsce na dysku | baza 0,35 GB i obrazki 1 GB |
| Pierwsza kopia zapasowa | 20 sekund na dysk, 45 sekund przez NFS; 1 GB |
| Każda następna | 10 sekund, 35 MB i nowe obrazki |

Przy zatwierdzaniu dużego serwera portal zapyta, jak szybko pobierać dane z TMDB. Sposoby opisuje [ADMINISTRATOR.md](ADMINISTRATOR.md), **Pobieranie z TMDB**.

Z portalu można korzystać od początku. Tytuły bez danych z TMDB mają na razie to, co przysłał Jellyfin.

## 8. Dockge, jeśli chcesz panel do kontenerów

Portal go nie potrzebuje. Dockge pokazuje w przeglądarce stan i logi kontenerów.

**Uwaga: kto wejdzie do Dockge, ma pełną władzę nad wszystkimi kontenerami i całym komputerem.** Dlatego używaj go tylko w sieci domowej, z mocnym hasłem, i nigdy nie dodawaj go do tunelu Cloudflare.

```
sudo mkdir -p /opt/stacks /opt/dockge
sudo chown $USER: /opt/stacks /opt/dockge
cd /opt/dockge
curl https://raw.githubusercontent.com/louislam/dockge/master/compose.yaml --output compose.yaml
nano compose.yaml
```

W pliku zmień linię `- 5001:5001` na adres tego komputera w domu:

```
      - 192.168.1.30:5001:5001
```

Uruchom i **od razu** utwórz konto, bo pierwsza osoba, która otworzy tę stronę, zostaje administratorem:

```
docker compose up -d
```

Panel jest pod adresem http://192.168.1.30:5001. **Filmodex instaluj i aktualizuj zawsze poleceniami z tej instrukcji**, bo aktualizacja zmienia też pliki obok `compose.yaml`.

## 9. Aktualizacja

**Filmodex.** Najpierw kopia, potem nowa wersja:

```
cd /opt/filmodex-portal
sh scripts/backup.sh
git describe --tags
git pull
sh scripts/init-secrets.sh
docker compose up -d --wait
```

Zapisz wersję, którą pokaże `git describe`. To wersja, do której można wrócić. Gdyby nowa nie działała, wpisz tę wersję i nazwę kopii, którą pokazał `backup.sh`:

```
git checkout v0.10.0-beta
docker compose pull
sh scripts/restore.sh /mnt/kopie/filmodex-20261226-030000
```

Zmiany zrobione w portalu po tej kopii przepadną. Przed następną aktualizacją wpisz `git checkout main`. Sprzątanie po aktualizacji opisuje [INSTALACJA.md](INSTALACJA.md#miejsce-na-dysku-po-aktualizacji).

**Debian i Docker**, na przykład raz w miesiącu. Portal będzie przez chwilę niedostępny i wróci sam:

```
sudo apt update
sudo apt full-upgrade
sudo reboot
```

Po restarcie zajrzyj do **Kopii zapasowych** w portalu. Jeśli folder jest niedostępny, choć TrueNAS działa, komputer podłączył udział później niż Dockera:

```
sudo mount -a
cd /opt/filmodex-portal
docker compose up -d --force-recreate --wait backup
```

## Czego nie sprawdzono

Sprawdzono w kontenerze z Debianem 13: polecenia instalujące Dockera i tworzenie kluczy. Na lokalnym udziale NFS w kontenerze: kopię z panelu z ustawieniem Mapall, przerwanie i powrót udziału w trakcie kopii, a także obrazki na tym udziale. Na dwóch serwerach S3 w kontenerach: przeniesienie obrazków, a na jednym z nich też kopię i odtworzenie.

**Nie sprawdzono:**

- instalacji Debiana na prawdziwym komputerze ani jego restartu,
- udziału ani S3 z prawdziwego TrueNAS i linii w `/etc/fstab`,
- prawdziwego Cloudflare Tunnel i połączenia pluginu przez niego,
- Dockge razem z Filmodexem.
