# Podręcznik administratora

*English version: [../ADMINISTRATOR.md](../ADMINISTRATOR.md)*

Instalację, kopie zapasowe i aktualizację opisuje [INSTALACJA.md](INSTALACJA.md).

## Pierwszy administrator

1. Na serwerze, w folderze `filmodex-portal`, odczytaj kod:

   ```
   cat secrets/setup_code
   ```

2. Otwórz stronę portalu, wpisz kod, swój e-mail i hasło (co najmniej 12 znaków).

Kod chroni portal przed przejęciem przez obcą osobę. Po utworzeniu konta przestaje działać.

**Zapisz hasło w menedżerze haseł.** Gdy jesteś jedynym głównym administratorem i nie masz ustawionej poczty, nikt nie zrobi Ci linku do nowego hasła. Ustaw pocztę albo nadaj tę rolę drugiej zaufanej osobie. Włącz też drugi krok logowania, opisany w [UZYTKOWNIK.md](UZYTKOWNIK.md).

Po 5 nieudanych próbach logowania z jednego miejsca na to samo konto trzeba odczekać 15 minut. Sesja wygasa po 7 dniach bez używania portalu, najpóźniej po 30 dniach.

## Podłączenie serwera Jellyfin

1. Otwórz **Serwery** i wybierz **Dodaj serwer**. Zobaczysz kod. Zapisz go od razu, bo portal pokazuje go tylko raz.
2. Wpisz adres portalu i kod w ustawieniach pluginu w Jellyfinie. Kod działa raz i przez 24 godziny.
3. W portalu wybierz **Odśwież**. Serwer ma stan „Czeka na zatwierdzenie”.
4. Sprawdź nazwę i wybierz **Zatwierdź**. Wskaż, jak szybko pobierać dane z TMDB (opis w części „Dane z TMDB”), i wybierz **Zatwierdź serwer**. Jeśli nie znasz tego serwera, wybierz **Odrzuć**.

| Stan | Co oznacza |
|---|---|
| Czeka na zatwierdzenie | Połączony, ale jeszcze nic nie może wysłać |
| Aktywny | Działa normalnie |
| Zablokowany | Wstrzymany, a jego filmy nie są pokazywane jako dostępne. Można go odblokować |
| Dostęp cofnięty | Wyłączony na stałe, chyba że podłączysz go ponownie |

## Ikona serwera

Każdy serwer ma od początku własną ikonę i kolor. Widać je wszędzie obok nazwy serwera. Ikona nie zmieni się, gdy dodasz inny serwer. Maile mają samą nazwę.

1. Otwórz **Serwery** i przy serwerze wybierz **Zmień ikonę**.
2. Kliknij ikonę albo kolor. Wybór zapisuje się od razu.
3. Możesz też użyć własnego obrazka: **Wybierz plik**, JPEG, PNG lub WebP, najwyżej 10 MB. Ustaw wycinek i wybierz **Zapisz ikonę**. Portal zachowuje tylko mały wycięty obrazek.

**Wróć do domyślnej** kasuje wybór i przywraca pierwszą ikonę.

Administrator serwera zmienia ikonę swojego serwera, a główny administrator każdego. Ikonę widzą osoby przypisane do serwera i jego administratorzy. W Jellyfinie nic się nie zmienia. Ikony są w kopiach zapasowych portalu, a dziennik zapisuje tylko to, że ktoś zmienił ikonę.

## Ponowne podłączenie

Użyj go, gdy plugin utracił swoje dane, rejestracja przerwała się w połowie albo chcesz przywrócić serwer z cofniętym dostępem.

1. Przy serwerze wybierz **Kod ponownego podłączenia**.
2. Wpisz kod w pluginie. Dopóki tego nie zrobisz, stare połączenie działa.

Serwer zostaje na liście jako ten sam. Jeśli miał cofnięty dostęp, trzeba go znów zatwierdzić.

## Import filmów

Import uruchamia plugin w Jellyfinie. W portalu, przy serwerze, zobaczysz, kiedy cała lista plików była ostatnio potwierdzona.

- Film z rozpoznanym ID (IMDb, TMDB lub TVDB) trafia do katalogu od razu.
- Film lub serial bez ID albo ze sprzecznymi ID czeka na moderację i nie jest widoczny w katalogu.
- Seriale przysyła plugin od wersji 0.2.0. Do moderacji trafia cały serial, a nie każdy odcinek.
- **Pierwszy import nowego serwera** kończy się, gdy portal zapisze wszystkie pozycje i dostanie okładki. Ekran Serwery pokazuje postęp, a potem datę zakończenia. Do tego czasu plugin od wersji z tą funkcją wstrzymuje pozostałe dane i wysyła je później. Gdy przez godzinę nie przyjdzie żadna okładka, portal kończy bez brakujących.
- **„Dane są niepełne”** na ekranie Serwery oznacza, że plugin nie mógł odczytać części bibliotek lub folderów. Portal zapisał resztę i niczego nie usunął. Sprawdź w Jellyfinie, czy te foldery są dostępne, na przykład czy dysk jest podłączony. Potem plugin przyśle pełne dane.
- **Zmiany** plugin wysyła od razu, a raz na dobę sprawdza całą listę. Zobacz [Porównanie i pełna lista](#porównanie-i-pełna-lista).
- Gdy film zniknie z Jellyfina, znika informacja o dostępności, a film zostaje w katalogu.

### Porównanie i pełna lista

Plugin od wersji 0.8.0 nie wysyła już codziennie całej listy. Porównuje z portalem checksumy i dosyła tylko różnice. Zadanie **Filmodex: pełna synchronizacja** w Jellyfinie też teraz tylko porównuje. Starszy plugin działa jak dotąd.

Przy serwerze zobaczysz jeden z tych stanów:

| Stan | Co oznacza | Co zrobić |
|---|---|---|
| **Cała lista plików potwierdzona** | porównanie nie znalazło różnic albo przyszła pełna lista | nic |
| **Lista niepełna** | serwer odpowiada, ale nie może odczytać części folderów. Portal niczego z nich nie usuwa, a data potwierdzenia stoi w miejscu | sprawdź w Jellyfinie, czy dysk jest podłączony |
| **Nie odpowiada** | serwer nie odezwał się od ponad godziny | sprawdź, czy Jellyfin działa i ma połączenie z portalem |

**Pełna lista od nowa** przydaje się, gdy dane w portalu wyglądają na błędne:

1. Otwórz **Serwery** i przy serwerze wybierz **Pobierz pełną listę od nowa**. Może to zrobić główny administrator i administrator tego serwera.
2. Poczekaj. Plugin odbierze prośbę w ciągu 15 minut. Ekran pokaże, co się dzieje, a na końcu ile pozycji przyszło i ile usunięto.

- **Zastąpione zostaną** lista plików tego serwera i dane z Jellyfina, także te bez zmian. Pliki, których nie ma na nowej liście, znikną na samym końcu.
- **Zostaną** tytuły w katalogu, historia, oceny, listy i ręczne poprawki.
- Gdy serwer nie może odczytać folderu, portal niczego nie usuwa i mówi o tym. Prośba czeka wtedy, aż folder wróci.
- Prosić można raz na godzinę. Prośba, której nikt nie wykonał, wygasa po 7 dniach.
- Plugin starszy niż 0.8.0 pomija prośbę. To samo robi przycisk **Pełna synchronizacja teraz** na stronie pluginu w Jellyfinie.

### Biblioteki serwera

Na ekranie **Serwery** każda biblioteka ma liczbę filmów i plików, pozycji do moderacji i ignorowanych oraz filmów bez opisu i bez okładki. Pod nimi jest suma serwera. Film z dwóch bibliotek liczy się w niej raz. Przy jednej bibliotece sumy nie ma. Seriale mają osobne liczby: seriale i pliki odcinków.

- Widać tylko biblioteki wybrane w pluginie. O pozostałych portal nic nie wie.
- Liczba filmów prowadzi do katalogu zawężonego do tej biblioteki. Odnośnik działa tylko wtedy, gdy ten serwer jest Ci przypisany (część „Kto widzi serwer”).
- Liczba pozycji do moderacji prowadzi do listy tych pozycji.
- Wynik ostatniej synchronizacji mówi, ile pozycji przyszło, ile jest w katalogu i dlaczego portal pominął pozostałe. Te szczegóły znikają po 30 dniach.
- Pasek okładek pokazuje, ile z nich serwer już przysłał.

### Co portal uznaje za nowe

Strona główna pokazuje nowości z datą dodania.

- **Nowy serwer lub nowo wybrana biblioteka** nie zasypie strony. Przy pierwszym imporcie liczy się tylko data dodania pliku z Jellyfina. Przysyła ją plugin od wersji 0.6.0.
- **Starszy plugin:** filmy z pierwszego importu nie pojawią się wśród nowości. Późniejsze pojawią się z dniem, w którym portal zobaczył je pierwszy raz.
- **Po aktualizacji portalu** lista może być na początku pusta. Zapełni się po pełnej synchronizacji z pluginem 0.6.0 albo gdy przybędzie coś nowego.
- **Nowością nie jest** zmiana nazwy pliku, lepsza jakość ani powrót pliku w ciągu 30 dni.
- **Tytuł z moderacji** ma datę, z którą przyszedł, a nie datę zatwierdzenia.

Osoba bez przypisanego serwera zobaczy podpowiedź, żeby poprosić o przypisanie. Nazw serwerów, do których nie ma dostępu, portal jej nie pokaże.

## Odświeżanie danych

Użyj go, gdy dane filmu lub serialu są stare albo niepełne.

- **Jeden tytuł:** na jego stronie rozwiń **Odświeżanie danych** i wybierz **Odśwież**.
- **Kilka tytułów:** w katalogu wybierz **Odśwież dane tytułów**, zaznacz je i wybierz **Odśwież zaznaczone**. Zaznaczenie zostaje po przejściu na inną stronę listy.
- **Dużo tytułów:** ustaw filtry i wybierz **Odśwież wszystkie pasujące**. Przy serialu serwer przysyła też dane jego odcinków.

| Skąd | Co przychodzi | Kiedy |
|---|---|---|
| TMDB | serwisy VOD, ocena, obsada, najważniejsza ekipa, zwiastun, daty premier i brakujący kraj produkcji, a dla tytułów spoza serwerów także tytuł, opis, gatunki i plakat | zwykle w ciągu minuty |
| TheTVDB, tylko seriale | lista sezonów i odcinków, daty emisji i brakujące tytuły | zwykle w ciągu minuty |
| Jellyfin | okładka, jakość, dźwięk i napisy oraz pola z zakresu importu | do 15 minut |

- Pola poprawione ręcznie się nie zmienią.
- **Danych nowszych niż doba portal nie pobiera z TMDB i TheTVDB ponownie**, także przy odświeżaniu wielu tytułów. Napisze, ile ich pominął. Wyjątki: ostatnia próba się nie udała, zmienił się numer tytułu lub kraj albo dane są niepełne.
- Na stronie tytułu każde źródło ma swój wiersz: co przyjdzie, kiedy i co jest teraz. Źródło, z którego nic nie przyjdzie, podaje powód.
- Przy filmie widać, na co jeszcze czeka i co już przyszło. Ponowne kliknięcie niczego nie dodaje do kolejki.
- Gdy serwer ma kilka plików tego tytułu i przysłał dane tylko części z nich, portal poda, ile przyszło, a ile nie.
- Serwer z pluginem starszym niż 0.1.2 nie zna tej funkcji. Prośba wygasa dobę po odebraniu przez serwer albo po tygodniu, jeśli jej nie odbierze.
- Gdy pobieranie z TMDB jest wyłączone, odświeżą się tylko dane z serwerów.
- Moderator i główny administrator odświeżą każdy tytuł. Administrator serwera tylko tytuły ze swoich serwerów i bez TMDB.

## Jak stare mogą być dane

Portal pyta TMDB i TheTVDB o ten sam tytuł tylko wtedy, gdy ma to sens:

| Wiek danych | Co robi portal |
|---|---|
| do 24 godzin | nie pyta ponownie, nawet po kliknięciu **Odśwież** |
| ponad 7 dni | pyta, gdy ktoś otworzy stronę tytułu. Strona na to nie czeka, a prośba jest jedna, choćby otworzyło ją wiele osób |
| ponad 30 dni | pyta sam, w tle i po trochu, gdy nic innego nie czeka. Najpierw tytuły z serwerów, list, śledzone i te, o które ktoś prosił |

Te trzy liczby zmieni główny administrator w **Kluczach i połączeniach**, w części **Jak często odświeżać dane**. Obok widać, ile requestów dziennie to daje teraz, a ile po zmianie. Otwarte strony i ręczne odświeżanie dochodzą osobno.

- **Śledzone tytuły i zbliżające się premiery** mają własną, częstszą zasadę.
- **Lista serwisów VOD może mieć ponad 30 dni**, także w filtrze „w moich subskrypcjach”. Data sprawdzenia jest na stronie tytułu.
- **Zakończone seriale** odświeżają się z TheTVDB tylko ręcznie albo po otwarciu strony, gdy dane mają ponad 30 dni.
- Po aktualizacji portalu ani po zmianie tych liczb nic nie rusza naraz.

## Moderacja

W **Moderacji** są pozycje, których portal nie umiał dopasować. Wybierz **Zdecyduj**, a potem jedną z możliwości:

| Decyzja | Kiedy |
|---|---|
| Dopasuj do filmu z katalogu | film już jest w portalu |
| Podaj ID albo utwórz film | znasz ID albo filmu jeszcze nie ma |
| Ignoruj | pozycja nie jest filmem lub nie ma być w katalogu |

- Decyzja obejmuje wszystkie wersje filmu na tym serwerze. Kolejny import nie zapyta drugi raz, chyba że w Jellyfinie zmienią się ID.
- **Tytuł nowego filmu zobaczą wszyscy.** Jeśli jest nazwą pliku, popraw go przed zapisaniem.
- Opis i gatunki dopasowanego filmu serwer przyśle zwykle w ciągu 15 minut.
- Ignorowane pozycje zobaczysz po zaznaczeniu **Pokaż ignorowane**.

Chcesz zatwierdzać każdy nowy film? Wyłącz **Dodawaj nowe tytuły automatycznie** w **Ustawieniach**. Po ponownym włączeniu portal poprosi serwery o czekające filmy, po 100 naraz co 15 minut. Resztę przyniesie najbliższe porównanie list.

### Zgłoszone listy

Na dole **Moderacji** są listy, które widzą wszyscy zalogowani i które ktoś zgłosił. Możesz ukryć całą listę albo tylko nazwę, opis i notatki. Wpisz powód, bo autor go zobaczy. **Zostaw, zamknij zgłoszenia** kończy sprawę bez zmian.

- List prywatnych i dla znajomych nie zobaczysz, nawet gdy ktoś przyśle Ci adres. Gdy autor zmieni zgłoszoną listę na prywatną, zniknie ona stąd.
- Kto zgłosił, portal nie pokazuje. W dzienniku zdarzeń zostaje sama decyzja i autor listy, bez jej nazwy i treści.
- Ukrycie zostaje, gdy autor poprawi listę. Zobaczysz wtedy oznaczenie **Zmieniona po ukryciu** i możesz ją przywrócić.

## Dodawanie i poprawianie filmów

- **Dodanie:** w **Moderacji** wybierz **Dodaj film lub serial ręcznie**. Tak dodasz też zapowiedź. Podaj ID, a portal sam połączy film z kopią, gdy pojawi się ona na serwerze.
- **Poprawianie:** przy filmie wybierz **Edytuj**. Import nie zmieni pól poprawionych ręcznie. Lista takich pól jest pod formularzem; wybierz pole, aby oddać je importowi. Kraje oddziel przecinkami, po polsku lub angielsku. Nazwę, której portal nie zna, pokaże tak, jak ją wpiszesz.
- **Seriale:** dodajesz je i poprawiasz tak samo, a przy dodawaniu wybierasz **Rodzaj**. Serial ma też rok zakończenia i stan. Odcinków nie poprawia się ręcznie, przychodzą z serwerów.
- **Ukrycie:** filmów się nie usuwa, można je ukryć, o ile nie mają kopii na serwerach. Ukryty film wróci sam, gdy pojawi się na serwerze.

## Rozdzielanie błędnie połączonych filmów

Gdy serwer ma w Jellyfinie złe ID, jego film może trafić do cudzego wpisu.

1. Otwórz **Edytuj** przy filmie i znajdź **Kopie na serwerach**.
2. Przy właściwym serwerze wybierz **To inny film**.
3. Wskaż film z katalogu albo utwórz nowy. ID, które należą do nowego filmu, wpisz w formularzu, a zostaną przeniesione.

Tytuł, opis lub okładkę, które zły serwer zdążył wpisać do pierwszego filmu, popraw ręcznie.

## Listy „Chcę obejrzeć”

Listy są prywatne. Portal nie pokaże Ci, kto dodał film ani ile osób to zrobiło.

- **Ukryty film** zostaje na listach z informacją, że jest chwilowo niedostępny, i wraca razem z filmem.
- **Po rozdzieleniu** na listach zostaje pierwotny film. Nowy film każdy musi dodać sam.

**Własne listy** użytkownicy pokazują sami, komu chcą. W portalu widzisz te same co każdy inny zalogowany, a prywatnych nie widzisz wcale. Statystyk oglądania innej osoby też nie zobaczysz.

**Śledzone tytuły i adresy kalendarzy są tak samo prywatne.** Portal nie pokaże Ci, kto co śledzi ani ile osób to robi. Adres kalendarza nie trafia do logów. Jeśli przed portalem stoi Twój własny serwer pośredniczący, wyłącz w nim zapisywanie adresów `/api/calendar/feed/`, bo sam adres wystarcza do odczytania czyjegoś kalendarza.

## Prośby o tytuły

Prośby są w menu **Administracja**, w **Prośbach o tytuły**. Obok widać liczbę nowych. Administrator serwera widzi prośby do swoich serwerów, a główny administrator wszystkie.

- **Przyjmij** mówi chętnym, że się tym zajmiesz. Niczego nie pobiera.
- **Odrzuć** wymaga powodu. Zobaczą go wszyscy, którzy o to proszą. Decyzję możesz zmienić, dopóki prośba nie jest zrealizowana.
- **Zrealizowana ustawia się sama**, gdy tytuł pojawi się na tym serwerze, zwykle w ciągu minuty po synchronizacji.
- **Jeden tytuł na jednym serwerze to jeden wpis** z listą chętnych. Najwyżej są te, na które czeka najwięcej osób.
- **Limit otwartych próśb** jednej osoby ustawia główny administrator na dole tego ekranu. Na początku jest to 10.
- **Tytuł, rok i plakat pochodzą z TMDB.** Bez włączonych danych z TMDB zobaczysz tylko numer i link, który warto otworzyć przed decyzją.

Portal nigdy nie otwiera wklejonego adresu. Bierze z niego sam numer.

## Czego nie ma w Jellyfinie

W katalogu są też tytuły, których nie ma na żadnym serwerze. Portal bierze ich tytuł, opis, gatunki, obsadę i plakat z TMDB.

- **Z prośby:** tytuł trafia do katalogu, gdy ktoś o niego poprosi. Samo sprawdzenie linku niczego nie dodaje. Jedna osoba doda tak najwyżej 20 nowych tytułów na dobę.
- **Z kolekcji:** portal dodaje wszystkie części kolekcji, z której masz w katalogu choć jeden film. Części przed premierą są zapowiedziami. Dodana część nie otwiera następnych kolekcji. Gdy z katalogu zniknie ostatni film kolekcji, znikną też jej części, o ile nikt ich nie ocenił, nie obejrzał ani nie dodał do listy.
- **Ekranizacje i remaki:** po włączeniu [Wikidaty](#ekranizacje-i-remaki-z-wikidaty) portal dodaje wszystkie filmy i seriale z numerem TMDB, które powstały na podstawie tej samej książki, sztuki, komiksu albo filmu co tytuł z katalogu. Zasady są takie jak przy kolekcji.
- **Z wyszukiwania premier:** portal sam dodaje najpopularniejsze zapowiedzi, patrz [Wyszukiwanie premier](#wyszukiwanie-premier).
- **Gdy tytuł pojawi się w Jellyfinie**, jego opis i okładka zastąpią te z TMDB. To nadal ten sam wpis, więc oceny, listy i prośby zostają.
- **Niechciany tytuł** możesz ukryć w **Edytuj**. Ukryty nie wróci po kolejnej prośbie. Wróci, gdy pojawi się na serwerze.
- **Strona główna, „Nowo dodane”, powiadomienia i newsletter** dotyczą tylko tytułów z serwerów.

**Jak je znaleźć:** wybierz **Administracja**, a potem **Czego nie ma w Jellyfinie**. To zwykłe wyszukiwanie z włączonym filtrem, więc możesz dołożyć gatunek, rok i inne filtry albo zapisać adres. Pod **Więcej filtrów** są trzy wybory tylko dla administratorów:

| Filtr | Co pokazuje |
|---|---|
| Nie ma w Jellyfinie | czego nie ma na Twoim serwerze, na żadnym z Twoich albo na żadnym serwerze w portalu. Serial bez ani jednego odcinka też jest brakiem. Główny administrator może wybrać każdy serwer |
| Skąd tytuł bez pliku | z prośby, z kolekcji filmów, ze znalezionej premiery albo plik zniknął z serwera |
| Tylko z otwartą prośbą | o co ktoś prosi na Twoich serwerach |

Przy tytule widzisz też, ile osób o niego prosi na Twoich serwerach. Wybierz tę liczbę, aby przejść do prośby.

## Braki i porządki

**Administracja**, a potem **Braki i porządki**. Główny administrator widzi wszystkie serwery, a administrator serwera tylko swoje. Portal tylko podpowiada: niczego nie kasuje ani nie zmienia w Jellyfinie.

Trzy kafle u góry to trzy działy. Przy brakach i duplikatach duża liczba mówi, ile tytułów jest na liście, a mniejsza, ilu odcinków lub plików to dotyczy. Przy plikach duża liczba to pliki podejrzane, a mniejsza to te prawie na pewno błędne.

### Braki w serialach

- Najpewniejsza jest lista z TVDB, bo ma numery i daty odcinków. Bez niej portal porównuje liczbę odcinków w sezonach z TMDB, więc powie „brakuje 2 z 10”, ale nie które. Pod wynikiem widać, skąd pochodzi.
- **Nie wiadomo** znaczy, że portal nie ma czego porównać. To nie to samo co komplet. Zwykle pomaga klucz TVDB, poprawne ID serialu albo odświeżenie jego danych.
- **Inna numeracja** znaczy, że numery na serwerze wyraźnie nie pasują do listy, na przykład przy kolejności z płyt DVD. Portal nie zgaduje wtedy, czego brakuje.
- Odcinków przed emisją portal nie liczy. Odcinki specjalne pokaże po zaznaczeniu **Licz też odcinki specjalne**.
- Liczby z TMDB pojawią się przy najbliższym zwykłym odświeżeniu serialu. Portal nie wysyła po nie dodatkowych requestów.

### Duplikaty

Portal zestawia pliki tego samego filmu lub odcinka na jednym serwerze, wskazuje najlepszy i mówi dlaczego. Kolejno liczą się: rozdzielczość, HDR, polski dźwięk lub napisy, liczba kanałów i napisy.

**Różne wersje** to osobny widok. Są tam pliki, które różnią się celowo: długością (np. wersja reżyserska), 4K obok niższej jakości, językami albo biblioteką. Ten sam plik w dwóch bibliotekach też tu trafi.

- **Zanim skasujesz plik, sprawdź go w Jellyfinie.** Portal widzi tylko dane techniczne.
- Przy każdym pliku widać rozmiar, a przy tytule i na kaflu miejsce, które zajmują nadmiarowe pliki. Kolejność **Najwięcej miejsca na górze** pokaże, od czego zacząć.
- Rozmiar i długość przysyła plugin od wersji 0.7.0. Bez nich portal nie policzy miejsca i może nie odróżnić wersji reżyserskiej. Napisze o tym przy plikach.

### Pliki

Tu jest każdy plik filmu i odcinka. U góry wybierasz gotowy filtr, na przykład **Podejrzane pliki**, **Bez polskiego dźwięku** albo **Słaba jakość**. Zdanie nad listą mówi, co widzisz.

- **Zmień filtr** otwiera warunki. Każdy ma trzy części: co, porównanie i wartość. Możesz wymagać wszystkich warunków albo dowolnego z nich, a kilka połączyć w grupę. Lista zmienia się od razu.
- **Nie wiadomo** to osobne porównanie. Gdy portal nie zna na przykład języka ścieżki, taki plik nie trafi do „bez polskiego dźwięku”.
- **Zapisz jako mój filtr** zachowuje warunki, kolejność i kolumny pod Twoją nazwą. Widzisz go tylko Ty. Główny administrator może zaznaczyć **Udostępnij administratorom serwerów**. Każdy zobaczy wtedy wyniki tylko ze swoich serwerów. Filtra z wybranym serwerem lub biblioteką nie da się udostępnić.
- Gotowy filtr, którego nie używasz, schowasz przez **Ukryj ten filtr**. Zniknie tylko Tobie.
- **Kolumny** wybierasz nad listą, a nagłówek kolumny zmienia kolejność. Serial rozwija się do sezonów, a sezon do odcinków.
- **Słaba jakość** to pliki poniżej progu, które nie mają lepszej kopii. Na początku próg to 720p. Zmienisz go dla każdego serwera pod przyciskiem **Progi**.

### Nikt nie oglądał

Gotowy filtr **Nikt nie oglądał** pokazuje tytuły, których nikt nie zaczął na tym serwerze, od największych. Nad listą jest ich liczba i łączny rozmiar. Możesz dołożyć warunki: bibliotekę, rozmiar, datę dodania albo rodzaj. Wynik zapiszesz przez **Pobierz listę (CSV)**.

**„Nikt” znaczy tylko: nikt z kont połączonych z portalem.** Portal nie wie, co oglądały osoby bez połączonego konta, co ktoś usunął ze swojej historii i co obejrzano poza Jellyfinem. Nad listą i w pliku CSV widzisz, ile kont jest połączonych i ile przysłało historię. Zanim skasujesz plik w Jellyfinie, zapytaj domowników. Portal sam niczego nie kasuje.

- Serial liczy się w całości: wystarczy jeden zaczęty odcinek, żeby nie był na liście.
- Obejrzenie na innym serwerze i oznaczenie w portalu się nie liczą.
- Gdy żadne konto nie przysłało historii, portal pisze „nie wiadomo”, a nie „nikt”.
- Portal mówi tylko „nikt” albo „ktoś”. Nie powie kto, kiedy ani ile osób. **Gdy połączone jest jedno konto, „ktoś” i tak wskazuje tę osobę.**

### Podejrzane pliki

Portal zgaduje z liczb, które Jellyfin podaje o pliku. Samego pliku nie otwiera, więc zawsze sprawdź go w Jellyfinie.

| Powód | Kiedy się pojawia |
|---|---|
| Pusty plik, brak obrazu, długość zero | zawsze prawie na pewno błędny |
| Jellyfin nie odczytał tego pliku | znany jest tylko rozmiar, a plik ma ponad dobę |
| Brak dźwięku | warto sprawdzić, bo niemy film też tak wygląda |
| Za krótki, za długi | długość wyraźnie inna niż w TMDB lub TVDB. Odcinek bez tych danych portal porównuje z resztą sezonu |
| Bardzo krótki film | poniżej 20 minut, gdy TMDB nie zna długości |
| Prawdopodobnie ucięty | cały plik ma mniejszą przepływność niż sam obraz albo dużo mniejszą niż reszta sezonu. Jellyfin podaje wtedy długość całego filmu, więc po niej tego nie widać |
| Za mała, za duża przepływność | bardzo daleko od typowej dla tej rozdzielczości i kodeka |
| Ten sam plik pod innym tytułem | dwa tytuły mają identyczny rozmiar i długość, więc jeden ma pewnie zły opis |

- **Prawie na pewno błędny** i **Warto sprawdzić** to osobne oceny. Wersja reżyserska, różnica 24 i 25 klatek, film krótkometrażowy, animacja i plik z dwoma odcinkami zwykle nie budzą podejrzeń.
- Za dużo albo za mało wyników? Zmień wartości pod przyciskiem **Progi**. **Przywróć domyślne** cofa zmiany. Każdy serwer ma własne progi.
- Długość z TMDB i TVDB pojawi się przy zwykłym odświeżeniu tytułu, bez dodatkowych requestów. Zakończonego serialu portal sam nie odświeża w TVDB, więc użyj odświeżenia na jego stronie albo zdaj się na porównanie z resztą sezonu.
- Gdy plugin nie przysyła danych o plikach, ekran o tym mówi. Zaktualizuj plugin do wersji 0.7.0 i zrób pełną synchronizację.

### Pomijanie i eksport

- **Pomiń** chowa tytuł, a **Pomiń sezon** jeden sezon, i to tylko w tym dziale. Widzą to wszyscy administratorzy tego serwera. Cofniesz to po zaznaczeniu **Pokaż pominięte**.
- W dziale **Pliki** możesz też pominąć jeden plik. Wróci na listę, gdy się zmieni. Osobno pomijasz pliki podejrzane, słabą jakość i brak polskiego, a wspólnie w pozostałych filtrach.
- **Pobierz listę (CSV)** zapisuje całą listę z wybranymi filtrami. Ścieżek do plików w niej nie ma. Apostrof przed tytułem, który zaczyna się od znaku „=”, pilnuje, żeby arkusz nie policzył go jak wzoru.

## Powiadomienia

Pod dzwonkiem dostajesz też: nowe prośby, tytuły czekające w moderacji, serwer, który nie odzywa się od doby, i nieudane kopie zapasowe. Każdy widzi tylko to, do czego ma prawo. Pierwszy import serwera nie wysyła powiadomień. Nie wysyła ich też to, co uzbierało się przed odtworzeniem kopii albo gdy portal lub serwer nie działał przez ponad tydzień: powiadomienia o nowych plikach wracają po pierwszym pełnym imporcie.

O czym ma przychodzić e-mail, każdy wybiera sam na stronie konta, także administrator. Tytuł nie trafi do kogoś, kto stracił dostęp do serwera, nawet gdy mail już czekał w kolejce.

## Łączenie kont i historia oglądania

Osoby łączą swoje konta same, opis jest w [podręczniku użytkownika](UZYTKOWNIK.md#połączenie-konta-z-jellyfinem). Potrzebny jest plugin, który to obsługuje, zakończony pierwszy import i przypisanie osoby do serwera. Plugin dowiaduje się o łączeniu po kilkunastu minutach od aktualizacji portalu.

- **Administrator Jellyfina może połączyć konto za kogoś**, na stronie ustawień pluginu. Widzi tam nazwy wyświetlane osób przypisanych do jego serwera, bez adresów. Osoba dostaje w portalu powiadomienie i może to cofnąć.
- **Odebranie dostępu do serwera i cofnięcie serwera kończą połączenie.** Historia zostaje u osoby. Zablokowanie serwera tylko ją wstrzymuje.
- **Nie zobaczysz w portalu, kto co ogląda ani jak ocenił.** Przy tytule jest liczba osób i nazwy tych, które się na to zgodziły. W dzienniku zdarzeń jest samo połączenie i rozłączenie, bez tytułów.
- **Podpowiedzi „Co obejrzeć” też są prywatne.** Każdy widzi tylko swoje i sam może je wyłączyć. Portal liczy je na tym komputerze, bez nowych połączeń z Internetem.
- **Znajomi, grupy, zgody i głosy są prywatne.** Nie zobaczysz ich w portalu ani w dzienniku zdarzeń. Zablokowanie konta od razu ukrywa tę osobę przed innymi we wszystkich grupach i głosowaniach.
- **Po odtworzeniu kopii zgody na historię w grupach nie wracają**, bo ktoś mógł je w międzyczasie cofnąć. Każdy daje je od nowa. Blokady między osobami wracają takie, jak w dniu kopii, bez późniejszych.
- Dane są w bazie i w kopiach zapasowych, więc osoba z dostępem do nich może je odczytać.

## Historia i cofanie

**Historia zmian** pokazuje, kto, kiedy i co zmienił, także zmiany z importu. Ręczną zmianę cofniesz przyciskiem **Cofnij**. Inne pola zostaną bez zmian. Portal odmówi, jeśli to samo zmieniło się później. Cofnięcie decyzji zwraca też przeniesione ID, a utworzony razem z nią film zostaje ukryty.

## Okładki

Portal sam prosi pluginy o brakujące okładki. Po imporcie mogą się więc pojawić z opóźnieniem. Zapisuje je zmniejszone (najwyżej 600 na 900 pikseli), a kopia zapasowa je obejmuje. Okładki widzą tylko zalogowani.

## Zakres importu

Tytuł, rok, okładka, ID i dane techniczne są pobierane zawsze. Opisy, gatunki, kraje, osoby, czas trwania, klasyfikacja wiekowa i oceny są na początku wyłączone.

1. Otwórz **Ustawienia** i zaznacz pola. Ustawienie dotyczy wszystkich serwerów.
2. Poczekaj. Plugin zauważy zmianę w ciągu 15 minut i przyśle pełną listę z nowymi danymi.

**Wyłączenie pola zatrzymuje jego pobieranie, ale zebrane dane zostają w katalogu.**

Opisy i okładki mogą być chronione prawem. Upewnij się, że możesz je pokazywać użytkownikom portalu.

## Domyślny wygląd

W **Ustawieniach**, w części **Domyślny wygląd**, wybierz jeden z trzech wyglądów. Zobaczą go osoby niezalogowane i te, które nie wybrały własnego na ekranie konta. Na początku jest to „Sala kinowa”. Zmienia go tylko główny administrator.

## Kto widzi serwer

Każdy zalogowany widzi cały katalog. To, na którym serwerze jest film, widzą tylko osoby przypisane do tego serwera. **Dotyczy to także Ciebie.**

1. Otwórz **Serwery** i przy serwerze wybierz **Kto widzi ten serwer**.
2. Zaznacz osoby. Zmiana działa od razu.

## Zapraszanie osób

1. Otwórz **Użytkownicy**, wpisz adres osoby i wybierz **Utwórz zaproszenie**.
2. Jeśli poczta jest ustawiona, portal wyśle link. Jeśli nie, skopiuj go z ekranu i przekaż sam. Portal pokazuje go tylko raz.

Link działa raz, przez 7 dni. Kto go ma, ten założy konto na podany adres, więc nie publikuj go. Do otwarcia linku z innego komputera portal musi być z niego dostępny.

## Role

W **Użytkownikach** przy osobie wybierz **Role**. Zmiana działa od razu.

| Rola | Może | Nie może |
|---|---|---|
| Główny administrator | wszystko | |
| Moderator | moderacja, edycja, odświeżanie filmów i historia | widzieć adresów e-mail, ekranu Serwery i ustawień |
| Administrator serwera | zobaczyć swój serwer, odpowiadać na prośby o tytuły na nim, zobaczyć jego braki i duplikaty, zobaczyć jego biblioteki i pozycje do moderacji, odświeżyć z niego dane filmów, przypisać do niego osobę po dokładnym adresie, zmienić jego ikonę | zmieniać katalogu, stanu serwera i ustawień, widzieć innych serwerów i listy kont |

Portal nie pozwoli odebrać roli ani zablokować ostatniego głównego administratora.

## Hasła, blokady i sesje

Przy osobie w **Użytkownikach**:

- **Pokaż link do hasła** lub **Wyślij link do hasła:** działa raz, przez 24 godziny. Po ustawieniu hasła osoba zostanie wylogowana wszędzie.
- **Wyloguj wszędzie:** kończy sesje, konto działa dalej.
- **Usuń avatar:** ta osoba wraca do domyślnego. Użyj tego, gdy ktoś zgłosi obraźliwy obrazek.
- **Zablokuj:** wylogowuje od razu i nie pozwala się zalogować. Można odblokować.

**Avatary** widzisz tak jak każdy inny: tylko te, które ktoś pokazał Tobie lub wszystkim. Portal nie powie, czy ktoś ma własny, także przy usuwaniu. Dziennik zapisuje, kto i komu usunął avatar, bez obrazka. Obrazki są w bazie i w kopiach zapasowych, więc osoba z dostępem do nich może je zobaczyć.

## Usunięte konta

Każdy może sam zmienić swój adres e-mail i usunąć swoje konto. Zmiana adresu działa tylko przy ustawionej poczcie. Dziennik zapisuje oba zdarzenia, ale bez adresów i bez nazwy usuniętej osoby.

Ostatni główny administrator nie usunie swojego konta. Najpierw musi nadać tę rolę komuś innemu.

**Usunięte dane zostają w starszych kopiach zapasowych**, dopóki te kopie nie znikną.

## Ktoś stracił telefon i kody odzyskiwania

Upewnij się, że to naprawdę ta osoba, najlepiej w rozmowie. Potem w **Użytkownikach** wybierz przy niej **Wyłącz drugi krok**. Portal może poprosić o Twoje hasło i kod.

Portal usunie jej kody i passkeys, wyloguje ją wszędzie, zapisze to w dzienniku i wyśle jej wiadomość, jeśli poczta jest ustawiona. Osoba zaloguje się samym hasłem i powinna od razu włączyć drugi krok ponownie. Link do nowego hasła nie wyłącza drugiego kroku.

**Dotyczy to Ciebie, a nie ma innego głównego administratora?** Na serwerze, w folderze `filmodex-portal`, wpisz polecenie ze swoim adresem:

```
docker compose exec api dotnet Filmodex.Api.dll disable-mfa twoj@adres.pl
```

Może to zrobić każdy, kto ma dostęp do Dockera na serwerze. W dzienniku wpis nie ma autora.

## Logowanie przez Google

Jest wyłączone, dopóki nie podasz danych klienta. API portalu nie ma wtedy wyjścia do Internetu, dlatego najpierw je włącz: wpisz w pliku `.env` linię `FILMODEX_API_OFFLINE=false`, a potem polecenie `docker compose up -d --wait`.

1. W portalu otwórz **Ustawienia**, a potem **Logowanie przez Google**. Skopiuj adres powrotu.
2. W Google Cloud utwórz klienta OAuth typu „aplikacja internetowa” i wklej ten adres jako dozwolony adres powrotu.
3. Przepisz do portalu identyfikator i sekret klienta, a potem wybierz **Zapisz i włącz**.
4. Sprawdź logowanie w osobnym oknie, zanim się wylogujesz.

- **Google nie zastępuje zaproszeń.** Nowe konto powstanie tylko z zaproszenia albo przy włączonej publicznej rejestracji.
- **Istniejące konto** nie połączy się samo, nawet gdy adres jest ten sam. Właściciel loguje się dotychczasowym sposobem i łączy Google na ekranie swojego konta.
- Drugi krok obowiązuje także po zalogowaniu przez Google.
- **Zakres zgody:** przy logowaniu portal prosi Google tylko o adres e-mail. O nazwę i zdjęcie prosi dopiero wtedy, gdy ktoś wybierze zdjęcie z Google jako avatar, i zapisuje tylko zdjęcie. Gdy Google Cloud pyta o zakresy (scopes) aplikacji, zaznacz `openid`, `email` i `profile`.
- Po wyłączeniu osoby bez hasła i passkey się nie zalogują. Wyślij im link do hasła.

## Klucze i połączenia

W **Ustawieniach** wybierz **Klucze i połączenia**. Zobaczysz, czy ustawiono pocztę, Google oraz klucze TMDB, TVDB i MDBList.

Zapisany klucz widać tylko jako 4 ostatnie znaki. Możesz go zmienić lub usunąć. Klucz TMDB jest potrzebny do serwisów VOD, ocen, stron osób, kolekcji i zwiastunów.

**Sprawdź wpisany klucz** testuje klucz przed zapisaniem, a **Sprawdź zapisany klucz** ten, którego portal używa. Po kilku sekundach zobaczysz, czy klucz działa, czy TMDB go odrzuciło, czy konto jest zablokowane, czy nie ma połączenia, czy trzeba odczekać po zbyt wielu requestach.

Klucz TVDB jest potrzebny do listy odcinków seriali, a klucz MDBList do ocen z innych serwisów. Nie musisz ich podawać.

### Połączenia z Internetem

Na dole tego ekranu widać, z czym łączy się portal i co jest teraz włączone. To pełna lista:

| Dokąd | Co się łączy | Kiedy | Co wysyła |
|---|---|---|---|
| TMDB: `api.themoviedb.org`, `image.tmdb.org` | worker | gdy jest klucz i włączone serwisy VOD, a także przy sprawdzaniu klucza | klucz, numer tytułu w TMDB, IMDb lub TVDB, a także numer osoby, kolekcji lub tytułu, o który ktoś prosi; przy szukaniu premier zakres dat, kraj i numer platformy; po logotypy, zdjęcia osób i plakaty próśb tylko nazwę pliku |
| TVDB: `api4.thetvdb.com` | worker | gdy jest klucz TVDB i włączone pobieranie, a także przy sprawdzaniu klucza | klucz, PIN, numer serialu i język |
| IMDb: `datasets.imdbws.com` | worker | raz dziennie, gdy włączysz oceny IMDb | nic o katalogu: pobiera cały plik z ocenami |
| MDBList: `api.mdblist.com` | worker | gdy jest klucz MDBList, przy otwarciu lub dodaniu tytułu, a także przy sprawdzaniu klucza | klucz i numery tytułów w TMDB lub IMDb |
| Wikidata: `query.wikidata.org` | worker | gdy główny administrator włączy ekranizacje i remaki: raz na około 60 dni o każdy tytuł | numery tytułów z katalogu w TMDB i IMDb oraz numery dzieł w Wikidacie |
| Twój serwer poczty | worker | gdy jest co wysłać | login i hasło skrzynki, adres odbiorcy, treść wiadomości |
| Serwer S3 z ustawienia `FILMODEX_S3_URL` | API, worker i kopie | tylko gdy obrazki są w S3 | obrazki i podpis zrobiony kluczem |
| Google: `accounts.google.com` i adresy, które Google poda | API | tylko gdy ktoś loguje się przez Google | identyfikator i sekret klienta, jednorazowy kod |
| Zdjęcia kont Google: `lh3.googleusercontent.com` | worker | gdy ktoś wybierze zdjęcie z Google jako avatar, a potem przy jego logowaniu przez Google, najwyżej raz dziennie | tylko adres zdjęcia |
| Cloudflare | `cloudflared` | tylko przy włączonym tunelu | cały ruch między Internetem a portalem |

- **Baza i WWW nigdy nie wychodzą do Internetu.** API wychodzi tylko po wpisaniu `FILMODEX_API_OFFLINE=false` (logowanie przez Google) albo `FILMODEX_S3_OFFLINE=false` (obrazki w S3), a kopie tylko po tym drugim. Pilnują tego osobne sieci kontenerów, a nie samo ustawienie w panelu.
- **Przeglądarka łączy się tylko z portalem.** Okładki, logotypy i kroje pisma pochodzą z niego. Wyjątkiem są linki, które ktoś sam kliknie, i logowanie przez Google, które otwiera stronę Google.
- Portal nie sprawdza aktualizacji i nie wysyła statystyk. Przy instalacji i aktualizacji składniki pobiera Docker na Twoim komputerze.
- Kopie na udziale sieciowym wysyła Twój komputer, a nie portal.
- Pluginy Jellyfin łączą się z portalem, a portal nigdy z nimi.

## Dane z TMDB

Z TMDB portal pobiera serwisy VOD, w których jest film lub serial, ich logotypy i ocenę z liczbą głosów. Przy serialu także liczbę sezonów i odcinków. Bierze stąd też obsadę, reżyserię i najważniejszą ekipę (scenariusz, zdjęcia, muzyka, montaż, produkcja), link do zwiastuna, kolekcje oraz opisy i zdjęcia osób. Opisy i okładki pochodzą z Jellyfina, a z TMDB tylko przy tytułach, których nie ma na żadnym serwerze (patrz **Czego nie ma w Jellyfinie**). Gdy TMDB nie zna obsady tytułu, zostaje ta z Jellyfina. Biografię osoby portal pobiera dopiero przy otwarciu jej strony i kasuje po dobie. Nie ma jej też w nowych kopiach zapasowych. Funkcja jest wyłączona, dopóki nie podasz klucza TMDB. Klucz jest bezpłatny **do użytku niekomercyjnego**. Jeśli portal ma zarabiać, na przykład na opłatach lub reklamach, potrzebujesz osobnej umowy z TMDB.

**Zdobycie klucza:**

1. Załóż konto na https://www.themoviedb.org i zaloguj się, najlepiej na komputerze.
2. Otwórz https://www.themoviedb.org/settings/api, poproś o klucz i zaakceptuj regulamin.
3. Skopiuj **API Read Access Token**, czyli ten długi. Krótki **API Key** też zadziała, a portal sam rozpozna rodzaj. Długi jest lepszy, bo nie jest wysyłany w adresie strony.

**Włączenie:**

1. W **Kluczach i połączeniach** wklej klucz w polu **Nowy klucz TMDB** i zapisz go.
2. W części **Dane z TMDB** zaznacz **Pobieraj dane z TMDB**, wybierz **Kraj oferty VOD** i zapisz.
3. Pod spodem pojawi się **Pobieranie z TMDB** z postępem, który odświeża się sam.

### Jak szybko portal pyta TMDB

Cały portal wysyła najwyżej **10 requestów na 5 sekund**, równo rozłożonych. Film tylko z ID IMDb wymaga dwóch requestów.

TMDB dopuszcza około 40 requestów na sekundę, może to zmienić w każdej chwili i wymaga przerwy po odpowiedzi „za dużo requestów”. Dawny limit 40 na 10 sekund wyłączono 16.12.2019. Sprawdzono 26.12.2026 na stronie https://developer.themoviedb.org/docs/rate-limiting.

**Nowy serwer** nie czeka na TMDB: jego filmy i seriale są w katalogu od razu po synchronizacji. Dane z TMDB dochodzą później, sposobem wybranym przy zatwierdzaniu:

| Sposób | Tempo | 5000 filmów zajmie co najmniej |
| --- | --- | --- |
| Normalnie | 10 requestów na 5 sekund | 45 minut |
| Wolno | 1 request na sekundę | 1,5 godziny |
| Bardzo wolno | 1 request na 10 sekund | 14 godzin |
| Nie teraz | uruchomisz później | |

Możesz też ustawić najwyższą liczbę tytułów na dobę i godziny pracy. Portal pyta tylko o tytuły, których jeszcze nie zna z innego serwera.

- **Kilka nowych filmów i seriali** portal sprawdza sam. Gdy jest ich naraz ponad 100, czeka na Twój wybór. Tę liczbę zmienisz na dole części **Pobieranie z TMDB**.
- **Zmiana kraju** oznacza sprawdzenie wszystkich filmów od nowa, więc przy ponad 100 filmach też wybierzesz sposób.
- **W trakcie** możesz zmienić sposób, wstrzymać, wznowić albo przerwać. **Wstrzymaj całe pobieranie** zatrzymuje wszystko. Ponowne uruchomienie portalu niczego nie gubi.
- **Odświeżanie:** każdy tytuł mniej więcej raz na 30-40 dni, po trochu i dopiero po innych zadaniach. Zobacz [Jak stare mogą być dane](#jak-stare-mogą-być-dane). Tytuł, który ktoś śledzi i który ma jeszcze przed sobą premierę, co dwa dni. Przy 500 takich tytułach to około 250 requestów dziennie, a przy tytułach znanych tylko z numeru IMDb do dwóch razy tyle. Tempo pozostaje to samo.
- **Daty premier** przychodzą w tych samych odpowiedziach. Po aktualizacji do wersji z wyszukiwaniem premier portal raz sprawdza od nowa wszystkie znane tytuły, równo przez dobę. Kalendarz jest pełny następnego dnia, a przy wolniejszym tempie lub limicie na dobę później.

### Limit 6 miesięcy

Regulamin TMDB nie pozwala trzymać danych dłużej niż 6 miesięcy. Pole **Nie trzymaj danych z TMDB dłużej niż 6 miesięcy** jest na początku odznaczone.

- **Odznaczone:** portal nic nie usuwa z powodu wieku. Odpowiadasz za to jako administrator, a TMDB może zablokować klucz. Opis osoby i tak znika po dobie.
- **Zaznaczone:** portal odświeża tytuły, zanim miną 6 miesięcy, a starsze zdjęcia, plakaty i logotypy usuwa i pobiera ponownie, gdy ktoś otworzy stronę. Czego nie uda się odświeżyć, znika.
- **Włączenie przy starych danych** niczego nie robi naraz. Obok pola widać, ilu tytułów i obrazów dotyczy. Portal odświeża je przez około 20 dni, a po 30 dniach ukrywa to, czego się nie udało.
- Limit dotyczy tylko TMDB. Każdą zmianę zapisuje dziennik zdarzeń.
- **Po wyłączeniu TMDB** dane są ukryte, a po 180 dniach znikają z bazy, niezależnie od tego pola.

### Wyszukiwanie premier

Gdy dane z TMDB są włączone, portal codziennie szuka zapowiedzi i dodaje najpopularniejsze do katalogu i kalendarza. Ustawisz to w **Kluczach i połączeniach**, w części **Wyszukiwanie premier**.

| Ustawienie | Na początku | Co zmienia |
|---|---|---|
| Szukaj nadchodzących premier | włączone | Wyłączenie zatrzymuje szukanie, ale niczego nie usuwa |
| Kraje premier | kraj oferty VOD | Do 10 krajów. Oferta VOD i subskrypcje dotyczą nadal jednego kraju |
| Platformy z serialami | Netflix | Na których platformach szukać seriali |
| Jak daleko w przód | 6 miesięcy | Od 1 do 12 |
| Najwięcej filmów i seriali na miesiąc | 40 i 30 | Od 0 do 100. Zostają najpopularniejsze w TMDB |

- **Ile to pytań?** Przy ustawieniach początkowych najwyżej 41 dziennie o listy i 85 o znalezione tytuły. Każdy kolejny kraj dodaje około 17. Strona liczy to przed zapisaniem. Wspólny limit 10 requestów na 5 sekund się nie zmienia.
- **Jak często?** Najbliższy miesiąc codziennie, dalsze raz w tygodniu.
- **Co jest premierą?** Pierwsze wydanie w kraju, w kinie albo na platformie. VOD po kinie to późniejsze wydanie. Film wydany gdzieś na świecie ponad rok wcześniej to premiera tylko wtedy, gdy TMDB zna jego wydania, a nie ma wśród nich tego kraju. Po trzech latach to zawsze wznowienie. Festiwale się nie liczą.
- **Znaleziony tytuł** nie trafia do „Nowo dodanych”, podpowiedzi, statystyk ani newslettera. Zostaje w katalogu po premierze. Zniknie, gdy premiera zostanie odwołana, a nikt go nie ocenił, nie śledzi ani nie ma na liście.
- **Pełny miesiąc:** nowy tytuł zajmie miejsce najsłabszego tylko wtedy, gdy jest wyraźnie popularniejszy, a tamtego nikt nie używa.

**Czego nie da się wiedzieć:**

- TMDB często nie podaje platformy filmu. Portal pisze wtedy „VOD”, zamiast zgadywać.
- Filmu na licencji, który po kinach trafi np. do Netflixa, TMDB zwykle nie zapowiada. Portal zobaczy go dopiero w ofercie VOD.
- Seriali SkyShowtime i Canal+ nie ma na liście platform, bo nie potwierdziliśmy ich numerów w TMDB.
- Film pokazany najpierw na festiwalu może nie trafić na światową listę premier. Znajdzie go wtedy lista wybranego kraju, jeśli ma tam datę.

### Subskrypcje osób

Każdy może na swoim koncie zaznaczyć serwisy, które opłaca. Lista serwisów pochodzi z oferty VOD kraju z ustawień TMDB. **W portalu nie widzisz, co kto zaznaczył**, chyba że ta osoba pokazuje to także Tobie. Wybór jest w bazie i w kopiach zapasowych. Po odtworzeniu kopii każdy pokazuje subskrypcje znowu tylko sobie.

### Gdy pobieranie się zatrzyma

Na każdym ekranie zobaczysz ostrzeżenie z przejściem do szczegółów. Wcześniejsze dane zostają.

| Powód | Co zrobić |
| --- | --- |
| TMDB nie przyjęło klucza | Wpisz poprawny klucz, a potem wybierz **Wznów**. Do tego czasu portal o nic nie pyta |
| Konto lub klucz zablokowane | Wyjaśnij to z TMDB, wybierz **Sprawdź zapisany klucz**, a potem **Wznów** |
| Za dużo requestów | Poczekaj do podanej godziny i wznów. Portal zaproponuje wolniejsze tempo |
| Brak odpowiedzi w trzech próbach | Sprawdź połączenie z internetem i wznów |

Kilka nowych filmów po awarii lub zbyt wielu requestach portal dokończy sam.

### Warto wiedzieć

- **Co wychodzi z portalu:** tylko ID filmu, serialu, osoby lub kolekcji i klucz, a przy pobieraniu logotypów i zdjęć nazwa pliku. TMDB nie dostaje danych o użytkownikach, serwerach ani plikach.
- **Logotypy serwisów** portal pobiera z TMDB i podaje z własnego adresu. Zanim się pojawią, widać nazwy. Pobiera najwyżej 2 na sekundę.
- **Film bez ID z TMDB lub IMDb** nie może być sprawdzony. Serial może mieć też ID z TVDB. Listę takich tytułów z przejściem do edycji znajdziesz pod **Pokaż tytuły bez ID**.
- **Kraj produkcji** portal bierze z TMDB tylko wtedy, gdy nie podał go Jellyfin. Tak jest zwykle przy serialach. Kraj wpisany ręcznie jest zawsze ważniejszy.
- **Ocena** ma podpis „TMDB”. Gdy TMDB jej nie ma, zostaje ocena z Jellyfina z podpisem „Jellyfin”.
- **Aktualizacja portalu** nie uruchamia pobierania od nowa dla filmów już sprawdzonych. Obsada i ekipa z TMDB oraz nowe linki do zwiastunów dojdą przy ich zwykłym odświeżeniu.
- **Obsada, ekipa i zwiastun** przychodzą razem z tytułem, bez dodatkowych requestów.
- **Kolekcje** kosztują 2 requesty każda, po polsku i po angielsku. Portal odświeża je co 2–3 miesiące.
- **Osoby** nie są pobierane z góry. Portal pyta o osobę dopiero, gdy ktoś pierwszy raz otworzy jej stronę: 1 request i 1 zdjęcie. Jeden użytkownik może wywołać najwyżej 60 takich pobrań na godzinę. Daty starsze niż 30 dni odświeżają się przy kolejnym otwarciu strony. Zdjęcie portal pobiera raz.
- **Zdjęcia przy nazwiskach:** gdy ktoś otworzy tytuł, portal pobiera małe zdjęcia osób, które widać, a po rozwinięciu listy także pozostałych. Każde raz, bez requestu do API TMDB. Jedna osoba może tak zamówić zdjęcia najwyżej 120 razy na godzinę, osobno od limitu stron osób. Jedno zdjęcie to około 5-10 kB.
- **Błędne zdjęcie:** moderator ma na stronie osoby przycisk **Błędne zdjęcie**. Zdjęcie znika od razu, a portal pyta TMDB o aktualne. Gdy TMDB ma nadal ten sam plik, zostaje rysunek. Decyzję można cofnąć, a obie są w dzienniku zdarzeń.
- **Zwiastunów** portal nie pobiera. Pokazuje tylko link do YouTube lub Vimeo, a łączy się z nim dopiero przeglądarka osoby, która go kliknie.
- **Tytuły, których nie ma na żadnym serwerze**, kosztują po 1 requeście i 1 plakacie. Części kolekcji czekają w kolejce za tytułami, które ktoś ogląda lub o które prosi, i trzymają się wybranego tempa. Gdy naraz przybędzie więcej niż 100 części, portal zapyta o sposób. O adaptacje nie pyta, tylko pobiera najwyżej 100 na godzinę. Ile tytułów powiązanych jeszcze czeka, zobaczysz w **Pobieranie z TMDB**. Portal odświeża je tak jak inne tytuły.
- **Po wyłączeniu TMDB** tytuły spoza serwerów znikają z katalogu. Na listach „Chcę obejrzeć” są wtedy oznaczone jako chwilowo niedostępne. Oceny i prośby zostają, a po włączeniu wszystko wraca. Dane z TMDB znikają z bazy po 180 dniach od wyłączenia.
- **Usunięcie klucza** lub wyłączenie TMDB ukrywa też serwisy VOD, oceny, obsadę, osoby, kolekcje i zwiastuny z TMDB.

Podpis „Źródło danych: JustWatch” i strona **O źródłach danych** są wymagane przez TMDB.

### Tytuły w językach

Portal pokazuje tytuły w języku, w którym ktoś go ogląda, a każdy może ułożyć własną kolejność u siebie na koncie. Wersję polską, angielską i oryginalną bierze z TMDB, także dla filmów z Jellyfina. Przychodzą w tym samym requeście co reszta danych, więc nie kosztują dodatkowych.

- **Źródła:** najpierw tytuł wpisany przez moderatora, potem TMDB. Nazwa z Jellyfina jest tytułem tylko wtedy, gdy TMDB nie zna filmu albo portal go jeszcze nie zapytał.
- **Inna nazwa w Jellyfinie** jest przy ikonie serwera w **Gdzie obejrzeć**. Widzą ją tylko osoby, które mają dostęp do tego serwera. Wyszukiwarka znajduje film po tej nazwie u każdego, ale pokazuje tytuł z portalu.
- **Zły tytuł** poprawisz w edycji filmu. Zmienia się tylko ta wersja językowa, którą wpiszesz.
- **Po aktualizacji** portal uzupełnia tytuły sam: przy małym katalogu przez kilka godzin, przy 30 000 tytułów przez 3 dni. Mieści się to w zwykłym limicie TMDB.
- **Bez TMDB** portal zna tylko tytuł z Jellyfina i oryginalny. Po wyłączeniu TMDB jego wersje znikają, a po włączeniu wracają.

### Tytuły, które czekają na dane

Tytuł, który portal sam dodał z kolekcji, z ekranizacji albo z kalendarza premier, pojawia się w katalogu dopiero z danymi z TMDB i plakatem. Do tego czasu widać go tylko z nazwy na stronie jego kolekcji. Na oceny nie czeka.

Od razu widać tytuły z serwerów oraz te, o które ktoś poprosił albo które zaczął śledzić. Tytuły widoczne przed aktualizacją zostają.

Ile tytułów czeka i dlaczego, sprawdzisz na karcie **Pobieranie z TMDB**:

- **Czekają na odpowiedź TMDB** albo **na plakat**: portal jeszcze do nich nie doszedł. Nie musisz nic robić.
- **TMDB nie odpowiedziało**: portal spróbuje ponownie następnego dnia.
- **Nie udało się pobrać plakatu**: portal próbuje raz dziennie. Jeśli liczba rośnie, sprawdź, czy serwer z portalem łączy się z `image.tmdb.org`.
- **TMDB nie zna tego numeru**: taki tytuł się nie pojawi. Tytuły z ekranizacji portal po pewnym czasie usuwa sam.

## Lista odcinków z TVDB

Z TVDB portal pobiera listę sezonów i odcinków seriali: numery, daty emisji i tytuły po polsku, a gdy ich nie ma, po angielsku. Dzięki temu strona serialu pokazuje, których odcinków brakuje. Tytuły z Jellyfina mają pierwszeństwo. Obrazków z TVDB portal nie pobiera.

1. Załóż konto na https://www.thetvdb.com i poproś o klucz na stronie https://www.thetvdb.com/dashboard/account/apikey.
2. W **Kluczach i połączeniach** wklej klucz w polu **Nowy klucz TVDB** i zapisz go. Pobieranie ruszy samo.
3. PIN podaj tylko do klucza opłacanego przez użytkownika. Zapisz go w części **PIN do klucza TVDB**, a potem sprawdź klucz.

Postęp, wybór sposobu przy ponad 100 nowych serialach, wstrzymanie i zatrzymania po błędach działają tak jak przy TMDB, ale w osobnej części **Pobieranie z TVDB**. Sposób wybrany przy zatwierdzaniu serwera dotyczy obu usług.

- **Ruch do internetu:** najwyżej 10 requestów na 5 sekund, zwykle dwa na serial. Zakończonych seriali portal sam nie odświeża, a o trwające pyta mniej więcej raz na 30-40 dni. O śledzone pyta co 4-5 dni, czyli przy 500 śledzonych serialach około 150 requestów dziennie więcej. Każdy możesz odświeżyć ręcznie na jego stronie.
- **Co wychodzi z portalu:** tylko ID serialu, klucz i PIN.
- **Serial bez ID TVDB:** portal używa ID podanego przez TMDB. Gdy go nie ma, dopisz ID w edycji serialu.
- **Usunięcie klucza** od razu ukrywa braki i kończy połączenia z TVDB.

Podanie TheTVDB.com jako źródła z linkiem jest warunkiem darmowego klucza.

## Oceny z IMDb i innych serwisów

Portal ma dwa dodatkowe źródła ocen. Oba są na starcie wyłączone i niezależne od TMDB. Oceny widać na stronie tytułu i w **Rankingu**. Na kafelkach zostają TMDB i społeczność.

### Plik IMDb

W **Kluczach i połączeniach**, w części **Oceny IMDb**, zaznacz **Pobieraj oceny IMDb** i zapisz. Klucz nie jest potrzebny.

- **IMDb pozwala używać tego pliku tylko do celów osobistych i niekomercyjnych.**
- Portal pobiera plik najwyżej raz na dobę, a gdy się nie zmienił, tylko to sprawdza. Zapisuje oceny tytułów z katalogu, które mają ID z IMDb.
- Uszkodzony lub ucięty plik nie kasuje wcześniejszych ocen. Datę i wynik ostatniego pobrania widać w tej samej części.
- Po braku połączenia portal próbuje ponownie za godzinę.

### MDBList

MDBList zbiera oceny z serwisów takich jak Trakt, Letterboxd, Rotten Tomatoes i Metacritic.

1. Załóż konto na https://mdblist.com i skopiuj klucz API z ustawień konta.
2. W **Kluczach i połączeniach** wklej go w polu **Nowy klucz MDBList** i zapisz.

**Przeczytaj warunki MDBList.** Darmowe konto jest dla właściciela i jego domowników. Pokazywanie ocen publicznie wymaga płatnego planu.

Darmowe konto ma 1000 requestów na dobę. Jeden request obejmuje do 200 tytułów. Portal dzieli je na dwie części:

| Część | Domyślnie | Do czego |
|---|---|---|
| Na żądanie | 200 | tytuły, które ktoś otworzył, i właśnie dodane |
| Kolejka | 0, czyli wyłączona | oceny całego katalogu, bez czekania, aż ktoś otworzy stronę |

- **Kolejka jest wyłączona, bo jej włączenie jest niezgodne z [zaleceniami MDBList](https://docs.mdblist.com/docs/api_usage.html).** Serwis prosi, żeby pobierać na żądanie, a nie według planu, i może ograniczyć albo zablokować klucz. Jeśli mimo to chcesz ją włączyć, wpisz liczbę w **Limitach zapytań**. Portal będzie o tym przypominał, dopóki nie wpiszesz 0. Dla 5000 tytułów wystarcza około 30 requestów na dobę, a dla 50 000 około 250.
- Kolejka nigdy nie używa części na żądanie. Gdy ta się skończy, otwarty tytuł czeka na początku kolejki albo do odnowienia limitu.
- O ten sam tytuł portal pyta najwyżej raz na 24 godziny, także gdy MDBList nic o nim nie ma. Ten odstęp możesz zmienić.
- Oceny starsze niż 7 dni portal kasuje. Pobierze je ponownie, gdy ktoś otworzy stronę tytułu.
- Na ekranie widać zużycie obu części, liczbę requestów zostających na koncie i godzinę odnowienia. Suma limitów nie może być większa niż limit konta.
- Zły klucz zatrzymuje pobieranie, a Ty zobaczysz ostrzeżenie. Po innych błędach portal robi coraz dłuższe przerwy.
- Usunięcie klucza od razu ukrywa te oceny.

Gdy tę samą ocenę podają dwa źródła, wygrywa bezpośrednie: plik IMDb przed MDBList i TMDB przed MDBList.

### Znaki przy ocenach

Każde źródło ocen ma znak narysowany dla portalu. Prawdziwe logo mają tylko TMDB i Jellyfin. Główny administrator może wgrać własny obrazek:

1. W **Kluczach i połączeniach** znajdź **Znaki przy ocenach** i wybierz **Źródło**.
2. Kliknij **Wybierz obrazek**: JPEG, PNG lub WebP, najwyżej 10 MB. Zapisuje się od razu i widzą go wszyscy.

**Za prawo do użycia obrazka odpowiada administrator.** Portal sam niczego nie pobiera. Obrazek może być szeroki, a przezroczyste tło będzie białe. **Wróć do znaku portalu** kasuje obrazek. Obrazki są w kopii zapasowej, a zmiany w dzienniku.

## Ekranizacje i remaki z Wikidaty

Wikidata mówi, na podstawie czego powstał film albo serial. Portal układa z tego kolekcje **Ekranizacje i remaki**. Ta funkcja ma oznaczenie **beta**, bo powiązania bywają niepełne lub błędne. Jak działają, opisuje [osobny dokument](ADAPTACJE.md).

**Na starcie to źródło jest wyłączone i portal nie wysyła do niego żadnego zapytania.** Klucz nie jest potrzebny. Włącza je tylko główny administrator:

1. Otwórz **Ustawienia**, a potem **Klucze i połączenia**.
2. W części **Ekranizacje i remaki z Wikidaty** zaznacz **Pytaj Wikidatę o ekranizacje i remaki**.
3. Kliknij **Zapisz ustawienie Wikidaty**.

- Pierwsze kolekcje pojawiają się po kilku minutach. Przy 5000 tytułów i 2000 dzieł całość zajmuje około półtorej godziny, bo portal pyta najwyżej raz na 10 sekund.
- W tej samej części widać, ile tytułów jest sprawdzonych, ile jest kolekcji i czy usługa odpowiada.
- Gdy Wikidata prosi o przerwę albo nie odpowiada, portal sam spróbuje później. Gdy odmówi odpowiedzi, zapisz ustawienie jeszcze raz, żeby spróbować ponownie.
- Portal dodaje do katalogu wszystkie tytuły z takiej kolekcji. Wymaga to włączonego TMDB.
- Kolekcja powstaje tylko dla tytułu, który jest na serwerze, z prośby albo z wyszukiwania premier. Część serii i adaptacja, które portal dodał sam, nie otwierają następnych.
- Nie ma kolekcji z fikcyjnych światów, gier, marek i franczyz, bo łączyłyby niezwiązane ze sobą tytuły.
- Gdy wszystkie tytuły są już w jednej zwykłej serii, portal nie pokazuje takiej kolekcji. Wystarczy jeden dodatkowy tytuł i kolekcja zostaje. Moderator może ją przywrócić: w **Popraw kolekcję** wystarczy cokolwiek zmienić.
- Po wyłączeniu portal przestaje pytać. Kolekcje zostają, ale w ciągu godziny z katalogu znikną dodane dla nich tytuły, których nikt nie używa.

### Poprawianie kolekcji

Moderator i główny administrator mają na dole strony kolekcji część **Popraw kolekcję**. Mogą tam zmienić opis, ukryć kolekcję, dodać i usunąć tytuł, połączyć dwie kolekcje i wydzielić nową. Zmiany są ważniejsze niż dane z Wikidaty. Każdą można cofnąć w **Historii zmian**.

Po ukryciu kolekcji albo usunięciu z niej tytułu portal w ciągu godziny usuwa z katalogu tytuły, które dodał tylko dla niej, o ile nikt ich nie używa. Po cofnięciu zmiany dodaje je ponownie.

## Poczta

Portal działa też bez poczty. Aby ją włączyć:

1. Otwórz **Ustawienia**, a potem **Poczta i rejestracja**.
2. Wpisz dane serwera SMTP od swojego dostawcy poczty i zapisz.
3. Wyślij wiadomość próbną. Wynik zobaczysz niżej, w **Ostatnich wiadomościach**, po wybraniu **Odśwież**.

- Zapisanego hasła nie da się zobaczyć, można je tylko zmienić. Po zmianie serwera lub loginu trzeba je wpisać ponownie.
- Nieudaną wiadomość portal ponawia do 6 razy, przez około 13 godzin, chyba że link wcześniej wygaśnie. Potem oznacza ją jako nieudaną.
- Najpierw wychodzą sprawy kont, na przykład linki do haseł, potem powiadomienia, a na końcu newsletter.
- **Pominięta** oznacza, że mail z powiadomieniem nie miał już czego przekazać, bo osoba na przykład wyłączyła maile albo straciła dostęp do serwera. **Wysyłanie przerwano** oznacza, że nie wiadomo, czy doszedł. Portal nie wysyła go drugi raz, a powiadomienie i tak jest pod dzwonkiem.
- Linki w wiadomościach zaczynają się od `FILMODEX_PUBLIC_URL` z pliku `.env`, a bez niego od `http://localhost`, który działa tylko na tym komputerze. Zmianę adresu opisuje [INSTALACJA.md](INSTALACJA.md).

**Publiczna rejestracja** pozwala założyć konto każdemu, kto ma dostęp do strony. Jest domyślnie wyłączona i wymaga poczty.

## Newsletter

**Administracja**, a potem **Newsletter**. Widzi go i wysyła tylko główny administrator. Dostają go tylko osoby, które same go sobie włączyły na stronie konta i mają potwierdzony adres. Nikogo nie da się zapisać za niego.

1. Wybierz **Nowy newsletter**. Szkic zapisuje się sam, a stan zapisu widać u góry ekranu.
2. **Napisz treść** po polsku, po angielsku albo w obu językach. Kto używa drugiego języka, dostanie treść w tym, który jest, a tytuły i stałe napisy w swoim.
3. **Zaznacz nowości.** Lista pokazuje, co doszło od ostatniego newslettera albo w wybranym czasie. **Zaznacz wszystko** dotyczy tego, co widać po wybraniu rodzaju i serwera. Kolejność zmienisz w **Wybrane i kolejność**.
4. **Obejrzyj podgląd** na komputer i telefon. **Jako kto** pokazuje mail w języku tej osoby i z nowościami z jej serwerów.
5. **Wyślij próbny mail do siebie**, a potem **Wyślij newsletter…**. Portal pokaże liczbę odbiorców i dopiero po potwierdzeniu wyśle go od razu albo o wybranej godzinie.

### Własny HTML

W tych miejscach portal wstawi swoje dane:

| Znacznik | Co się pojawi |
|---|---|
| `{{nowosci}}` | lista nowości, inna dla każdej osoby |
| `{{liczba}}` | liczba nowości u tej osoby |
| `{{portal}}` | adres portalu, także wewnątrz linku: `<a href="{{portal}}">` |

Po angielsku działają też `{{news}}` i `{{count}}`.

- Dozwolone są nagłówki, akapity, listy, tabele, pogrubienia, linki `https` i `mailto` oraz style wpisane w znacznikach (`style="color:#a3283a"`).
- Portal usuwa skrypty, formularze, ramki, obrazki, blok `<style>` i linki, które prowadzą gdzie indziej, niż pokazują. Pod treścią zobaczysz listę usuniętych rzeczy.
- Plakaty z listy nowości portal dołącza do maila sam. Gdy razem są za duże, dalsze tytuły są bez plakatu.
- Link do wypisania się jest zawsze na końcu i nie da się go usunąć.

### Wysyłka

- Lista powstaje osobno dla każdej osoby **w chwili wysyłki**, tylko z serwerów, do których ma wtedy dostęp. Kto nie ma żadnej z nowości, dostanie samą treść albo nic, zależnie od Twojego wyboru.
- **Zatrzymaj** wstrzymuje wysyłkę, a **Wznów** rusza dalej. Nikt nie dostanie wiadomości drugi raz. **Zakończ wysyłkę** kończy ją na stałe.
- Naraz wychodzi jeden newsletter. Zaplanowany poczeka, aż poprzedni się skończy.
- **Tempo** ustawisz pod listą newsletterów, na początku to 30 wiadomości na minutę. Dostawcy poczty mają własne limity, więc sprawdź swój przed większą wysyłką.
- **Pominięte** to osoby, które w trakcie wypisały się, straciły konto albo nie miały nowości. **Nieudane** to wiadomości odrzucone przez pocztę albo przerwane w połowie. Przerwanych portal nie powtarza, bo mogły dojść.
- W historii zostaje treść, daty i liczby, bez listy adresów.
- Po odtworzeniu z kopii wysyłka w toku jest zatrzymana, a zaplanowana wraca do szkicu. Kopia przywraca też zgody z dnia, w którym powstała. Kto wypisał się później, znów będzie zapisany, więc uprzedź o tym przed następnym newsletterem.

## Instalacja portalu jako aplikacji

Każdy może zainstalować portal ze swojej przeglądarki. Jak to zrobić, opisuje [podręcznik użytkownika](UZYTKOWNIK.md#filmodex-jako-aplikacja).

- **Na tym komputerze** działa to pod adresem `http://localhost:8090`.
- **Na telefonie potrzebna jest domena z HTTPS.** Przeglądarki nie instalują stron spod zwykłego `http://` ani spod adresu komputera w sieci domowej. Jak udostępnić portal pod domeną, opisuje [instrukcja instalacji](INSTALACJA.md#udostępnienie-w-internecie-przez-cloudflare-tunnel).
- Na prawdziwym telefonie jeszcze tego nie sprawdzono.
- Przeglądarka przechowuje tylko stronę „Brak połączenia z portalem”. Po aktualizacji portalu nikt nie musi czyścić przeglądarki.

**Gdyby strona „Brak połączenia” sprawiała kłopoty**, możesz ją wycofać. Wpisz w pliku `.env` linie `FILMODEX_SERVICE_WORKER=off`, `FILMODEX_IMAGES=filmodex-`, `FILMODEX_TAG=local` i `COMPOSE_FILE=compose.yaml:compose.build.yaml`. Portal zostanie wtedy zbudowany na Twoim komputerze, a nie pobrany:

```
docker compose up -d --build --wait
```

Zniknie z każdej przeglądarki, gdy ktoś otworzy w niej portal. Reszta działa bez zmian. Aby ją przywrócić, usuń te linie i wpisz `docker compose up -d --wait`.

## Wersja portalu

Na dole każdej strony, po zalogowaniu, jest numer wersji i data wydania. Podaj je, gdy zgłaszasz błąd. Po aktualizacji numer się zmienia. Jeśli widzisz stary, odśwież stronę.

## Kopie zapasowe

Otwórz **Ustawienia**, a potem **Kopie zapasowe**. Miejsce na kopie i przykłady dla dysku, NFS i SMB opisuje [INSTALACJA.md](INSTALACJA.md), **Kopia zapasowa**.

- **Folder trzeba raz potwierdzić.** Portal zostawia w nim ukryty plik `.filmodex-kopie` i po nim poznaje, że to nadal to samo miejsce. Nie usuwaj go. Dzięki niemu kopia nie trafi do pustego folderu, gdy dysk jest odłączony.
- **Każda kopia jest sprawdzana** od początku do końca. Dopiero wtedy ma stan **Sprawdzona** i dopiero wtedy portal usuwa stare.
- **Po odtworzeniu kopii** każdy avatar widzi znowu tylko jego właściciel, bo ktoś mógł go w międzyczasie ukryć. Avatar usunięty po dniu kopii wraca, więc obraźliwy usuń jeszcze raz.
- **Po odtworzeniu kopii** każdą własną listę widzi znowu tylko jej autor, z tego samego powodu.
- **Po odtworzeniu kopii** adresy kalendarzy przestają działać, bo ktoś mógł je w międzyczasie wyłączyć. Każdy tworzy sobie nowy.
- **Pominięta godzina:** gdy komputer był wyłączony, portal zrobi jedną kopię zaraz po uruchomieniu. Nieudaną powtarza co godzinę.

### Które kopie zostają

Domyślnie 7 dziennych, 4 tygodniowe i 6 miesięcznych. Portal zostawia najnowszą kopię z każdego z ostatnich dni, tygodni i miesięcy. Jedna kopia może liczyć się w kilku grupach. Panel od razu pokazuje, ile kopii zostanie, jak stara będzie najstarsza i ile zajmą miejsca.

- Liczą się tylko dni, w których była kopia. Po długiej przerwie portal nie usunie więc wszystkich starych kopii naraz.
- **Drugiej kopii z tego samego dnia portal nie trzyma.** Zostaje nowsza, także zrobiona przyciskiem.
- Portal usuwa tylko kopie, które sam zrobił w tej instalacji. Innych plików i kopii ze skryptu nie rusza.

### Ostrzeżenia

Gdy włączone kopie się nie robią, ostrzeżenie widać na każdym ekranie głównego administratora. Jest też powiadomienie pod dzwonkiem: po pierwszej nieudanej kopii, a potem raz w tygodniu, dopóki problem trwa. E-mail przychodzi, gdy zaznaczysz **Kopie zapasowe się nie robią** na stronie swojego konta. **Warto to włączyć.**

| Co widzisz | Co zrobić |
|---|---|
| Folder jest niedostępny | Podłącz dysk lub udział. Portal zauważy go sam w ciągu kilkunastu minut. Jeśli nie, wpisz `docker compose up -d --force-recreate --wait backup` |
| Inny folder | Jeśli zmiana jest celowa, wybierz **Użyj tego folderu** |
| Kopia stanęła albo folder nie odpowiada | Sprawdź NAS lub dysk. Portal przerywa kopię po 10 minutach bez postępu, a starsze kopie zostają |
| W kopii brakuje obrazków | Bazy są zapisane. Sprawdź **Obrazki** na dole tego ekranu i zrób kopię jeszcze raz |
| Brak zapisu | Popraw właściciela folderu albo `FILMODEX_BACKUP_USER` w `.env` |
| Brakuje miejsca | Zostaw mniej kopii albo wskaż większy dysk. Stare kopie są bezpieczne, bo portal usuwa je dopiero po udanej nowej |
| Kopie są na tym samym dysku co baza | Wskaż inny dysk. Portal rozpoznaje to tylko dla dysków w tym komputerze, więc brak ostrzeżenia nie jest gwarancją |
| Proces kopii nie działa | Wpisz `docker compose up -d --wait`, a potem `docker compose logs --tail 50 backup` |

### Klucze

W kopii nie ma kluczy, a bez nich nie da się jej odtworzyć. Panel przypomina o tym, dopóki nie potwierdzisz, że masz je zapisane osobno. Po zmianie kluczy przypomni znowu.

Kopii nie można pobrać ani odtworzyć z panelu. Dzięki temu ktoś, kto przejmie konto administratora, nie zabierze całej bazy.

## Obrazki

Okładki, zdjęcia, logotypy i avatary są w folderze albo na serwerze S3. Miejsce wybiera się w `.env`, co opisuje [INSTALACJA.md](INSTALACJA.md#gdzie-portal-trzyma-obrazki). Jego stan jest na dole ekranu **Kopie zapasowe**.

- **Gdy magazyn nie działa, portal działa dalej.** Zamiast okładek widać zastępczą grafikę, a główny administrator ma ostrzeżenie na każdym ekranie. Po powrocie magazynu wszystko wraca samo w ciągu pół minuty.
- **Nie usuwaj pliku `filmodex.txt`** z miejsca na obrazki. Po nim portal poznaje swój magazyn i nie zapisuje niczego w pustym folderze po odłączonym dysku.
- **Nieużywane obrazki znikają po dobie.** Dotyczy to też usuniętego avatara: nikt go już nie widzi, ale plik istnieje jeszcze do następnego dnia, a w kopiach dłużej.
- **Zgubione pliki** portal znajduje raz na dobę. Okładki, plakaty, zdjęcia i logotypy pobiera jeszcze raz. Avatarów, ikon serwerów i własnych znaków ocen nie da się pobrać, więc wracają domyślne.

| Co widzisz | Co zrobić |
|---|---|
| Magazyn nie odpowiada | Sprawdź dysk, NAS albo serwer S3 |
| Brak praw | Popraw właściciela folderu, `FILMODEX_PICTURES_USER` albo klucze S3 |
| Nie ma bucketu | Utwórz go na serwerze S3 |
| Puste miejsce | Podłącz dysk lub udział. Jeśli obrazki naprawdę zginęły, odtwórz je z kopii: `sh scripts/pictures.sh restore backup/filmodex-20261226-030000` |
| Magazyn innego portalu | Popraw folder lub bucket w `.env` |

### Przeniesienie obrazków do S3 albo z powrotem

1. Zrób kopię zapasową.
2. Wpisz klucze i ustawienia S3 według [INSTALACJA.md](INSTALACJA.md#gdzie-portal-trzyma-obrazki), ale **jeszcze bez linii `FILMODEX_PICTURES=s3`**. Potem:

   ```
   docker compose up -d --wait
   sh scripts/pictures.sh copy folder s3
   ```

   Portal działa w tym czasie normalnie. Przerwane polecenie uruchom ponownie, a zacznie od miejsca przerwania.
3. Dopisz `FILMODEX_PICTURES=s3` i przełącz portal. Drugie polecenie dokopiuje to, co przybyło w międzyczasie:

   ```
   docker compose up -d --wait
   sh scripts/pictures.sh copy folder s3
   ```

4. Gdy wszystko działa przez kilka dni, usuń stare pliki: `sh scripts/pictures.sh delete folder`. Polecenie odmówi, jeśli czegoś brakuje w nowym miejscu.

Z powrotem robi się to samo: `copy s3 folder`, zmiana na `FILMODEX_PICTURES=folder`, na końcu `delete s3`.

### Zmiana folderu na inny

Utwórz nowy, pusty folder według [INSTALACJA.md](INSTALACJA.md#gdzie-portal-trzyma-obrazki), a potem skopiuj do niego obrazki:

```
docker compose cp api:/pictures/. /mnt/dysk/filmodex-obrazki
```

Wpisz `FILMODEX_PICTURES_DIR` i `FILMODEX_PICTURES_USER` do `.env`, a potem `docker compose up -d --wait`. Obrazki dodane w trakcie kopiowania portal pobierze jeszcze raz sam. Avatary zmienione w tym czasie wrócą do domyślnych.

## Statystyki

**Administracja → Statystyki** pokazuje same liczby. Portal liczy je przy otwarciu i nie łączy się po nie z Internetem.

| Część | Co w niej jest | Kto widzi |
|---|---|---|
| Katalog | filmy, seriale i odcinki na serwerach, tytuły powtarzające się na kilku, moderacja; także tytuły dodane przez portal z powodem i kwarantanna | te dwie ostatnie liczby tylko główny administrator |
| Serwery Jellyfin | zawartość, miejsce na dysku, jakość, polski dźwięk, stan, ostatnia synchronizacja i wersja pluginu | każdy administrator, swoje serwery |
| Dane | jaka część tytułów ma opis, plakat, oceny, obsadę, serwisy VOD i listę odcinków, osobno dla każdego źródła, a także wiek danych i kolejka | każdy administrator, swoje tytuły |
| Nowe tytuły w czasie | ostatnie 12 tygodni i 12 miesięcy | każdy administrator, swoje serwery |
| Konta | aktywne osoby, logowania, ich sposób, ostatnia aktywność i maile | główny administrator |
| Portal | wielkość baz i obrazków, ostatnia udana kopia i wersja | główny administrator |

- **Administrator serwera widzi liczby policzone tylko z jego serwerów.** Nie zobaczy czasu kolejki ani niczego, z czego dałoby się wywnioskować zawartość cudzych.
- **Wiek danych** liczy się z ustawień w części [Jak stare mogą być dane](#jak-stare-mogą-być-dane).
- **Aktywna osoba** to ta, która otwierała portal w podanym czasie. Portal pamięta tylko ostatnią aktywność, bez historii.
- **Logowania pochodzą z dziennika zdarzeń**, który trzyma je rok.
- **Nie ma tu nic o tym, kto co ogląda, ocenia, śledzi ani czego szuka.**

## Prywatność, ciasteczka i regulamin

Na dole każdej strony są trzy odsyłacze: **Polityka prywatności**, **Ciasteczka** i **Regulamin**. Każdy otworzy je bez logowania. Portal ma gotowe teksty po polsku i angielsku. Zmienisz je w **Ustawienia → Prywatność i regulamin**.

**Co musisz uzupełnić:** imię i nazwisko albo nazwę, adres i kontakt osoby, która prowadzi portal. Dopóki brakuje choć jednej z tych rzeczy, na każdym ekranie widzisz przypomnienie. Te dane są publiczne.

**Domyślne teksty nie są poradą prawną.** Opisują, jak działa portal, ale nie znają Twojej sytuacji. Sprawdź przede wszystkim:

- z jakiego serwera poczty korzystasz i gdzie trzymasz kopie,
- czy udostępniasz portal przez Cloudflare i czy masz włączone logowanie przez Google,
- jak długo zostają kopie zapasowe,
- czy z portalu korzystają dzieci.

### Zmiana tekstu

1. Wybierz stronę i język. Każdy język zmieniasz osobno.
2. Popraw HTML. Znaczniki `{{portal}}`, `{{prowadzący}}`, `{{adres}}` i `{{kontakt}}` portal zastąpi danymi.
3. Wybierz **Podgląd**. Zobaczysz tekst i to, co portal z niego usunął: style, obrazki i skrypty.
4. Zapisz. **Przywróć domyślny** usuwa Twój tekst.

Portal nie przechowuje poprzednich wersji. Przed zmianą zapisz sobie kopię.

### Akceptacja regulaminu

- **Nowa osoba** akceptuje regulamin przy zakładaniu konta. Portal zapisuje datę i wersję. Kto zakłada konto przez Google, widzi pytanie zaraz po powrocie do portalu.
- **Obecne konta** portal pyta przy następnym wejściu. Bez zgody można otworzyć tylko te trzy strony i swoje konto, wylogować się albo usunąć konto.
- **Po istotnej zmianie** wybierz **Zmiana jest istotna, zapytaj ponownie**. Sam zapis tekstu nikogo o nic nie pyta.
- **Głównych administratorów portal nie pyta**, więc nie odetną się od niego. Konta testowego też nie.
- Pytanie zasłania ekrany portalu, ale nie blokuje API ani maili.

### Ciasteczka

Portal zapisuje w przeglądarce tylko to, czego potrzebuje do działania, dlatego nie ma paska z prośbą o zgodę. Pełna lista jest na stronie **Ciasteczka**. Jeśli przed portalem stoi inna usługa, która dodaje własne ciasteczka, dopisz je do tekstu.

## Dziennik zdarzeń

W **Użytkownikach** wybierz **Dziennik zdarzeń**. Zobaczysz logowania i ich sposób, zmiany zabezpieczeń, zaproszenia, zmiany ról, blokady oraz zmiany serwerów i ustawień. Wpisy znikają po roku, także te z adresami zaproszonych osób. Zmiany filmów są w **Historii zmian**.

## Testowy administrator

To dodatkowe konto do prób na własnym komputerze. Domyślnie jest wyłączone. Może mieć proste hasło, więc **nie włączaj go, gdy portal jest dostępny dla innych**. Portal nie uruchomi się, jeśli konto jest włączone i ustawiono publiczny adres.

Włączenie:

1. W pliku `secrets/test_admin` wpisz login w pierwszej linii, a hasło w drugiej.
2. W pliku `.env` w folderze `filmodex-portal` dopisz linię:

   ```
   FILMODEX_TEST_ADMIN=1
   ```

3. Zastosuj zmianę:

   ```
   docker compose up -d --force-recreate --wait
   ```

Jeśli nie ma jeszcze pierwszego administratora, na stronie wybierz **Mam już konto**. Po zalogowaniu zobaczysz ostrzeżenie, że konto jest włączone.

Konto testowe ma tylko hasło: nie włączysz na nim drugiego kroku ani Google.

### Przejście na własne konto

1. Wyloguj się z konta testowego. Zobaczysz ekran **Pierwszy administrator**.
2. Utwórz swoje konto tak, jak opisuje początek tego manuala. Kod startowy odczytasz poleceniem `cat secrets/setup_code`.
3. Sprawdź, że zalogowanie na nowe konto działa, a w **Użytkownikach** widać je jako głównego administratora.
4. W pliku `.env` zmień `FILMODEX_TEST_ADMIN=1` na `FILMODEX_TEST_ADMIN=0` i zastosuj zmianę:

   ```
   docker compose up -d --force-recreate --wait
   ```

Filmy, serwery, decyzje i ustawienia zostają. Przypisz się tylko do serwerów (**Kto widzi ten serwer**), bo przypisania i lista „Chcę obejrzeć” należały do konta testowego. Ono samo zostanie zablokowane, a zalogowane na nim osoby wylogowane.
