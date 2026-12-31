# Ekranizacje i remaki (beta)

*[English version](../ADAPTATIONS.md)*

Powiązania pochodzą z Wikidaty i mogą być niepełne lub błędne. Dlatego ta część portalu ma oznaczenie **beta**.

Portal ma dwa rodzaje kolekcji. **Seria** to kolejne części, na przykład „Toy Story” 1, 2 i 3. **Ekranizacje i remaki** to różne filmy i seriale zrobione na podstawie tej samej książki, sztuki albo wcześniejszego filmu.

| | Seria | Ekranizacje i remaki |
|---|---|---|
| Co łączy | To kolejne części | Opowiadają tę samą historię |
| Kolejność | Część po części | Od najnowszej |
| Skąd portal wie | TMDB | Wikidata |
| Zawartość | Filmy | Filmy i seriale |
| Oznaczenie | Nazwa kolekcji | Ikona książki albo filmu i podpis „Na podstawie: tytuł, autor” |
| Gdzie | **Kolekcje**, zakładka **Serie** | **Kolekcje**, zakładka **Ekranizacje i remaki** |

Jeden film może być i w serii, i w ekranizacjach i remakach.

## Skąd wiadomo, co do siebie pasuje

[Wikidata](https://www.wikidata.org) to otwarta baza, z której korzysta Wikipedia. Jest darmowa, nie wymaga klucza, a jej dane można swobodnie używać (licencja CC0). Przy filmie ma pole **„na podstawie”** oraz numery z IMDb i TMDB, więc portal nie musi zgadywać po tytule.

```mermaid
flowchart TD
    a["Film w katalogu<br/>numer IMDb lub TMDB"] --> b["Wikidata: na podstawie czego?"]
    b --> c["Opowieść wigilijna<br/>Charles Dickens"]
    c --> d["Wikidata: co jeszcze powstało<br/>na tej podstawie?"]
    d --> e["Lista filmów i seriali<br/>z numerami TMDB i IMDb"]
    e --> f{"Jest w katalogu?"}
    f -- "tak" --> g["Zwykły kafelek:<br/>jakość, serwery, ocena"]
    f -- "nie, ma numer TMDB" --> k["Portal dodaje go sam,<br/>z plakatem i opisem"]
    f -- "nie, bez numeru TMDB" --> h["Kafelek z tytułem<br/>i przyciskiem Wyślij prośbę"]
    g --> i["Kolekcja<br/>Na podstawie: Opowieść wigilijna"]
    k --> i
    h --> i
```

**Przykład** sprawdzony 28.12.2026: „Ebenezer Scrooge. Opowieść wigilijna” (2026) powstał na podstawie „Opowieści wigilijnej” Dickensa. Wikidata zna 89 dzieł na podstawie tej książki, a 68 z nich ma numer TMDB. Są tam wersje z 1938, 1951 i 2009 roku, ale też „Opowieść wigilijna Muppetów”.

**Drugi przykład: nowa wersja filmu.** „Funny Games U.S.” (2007) jest w Wikidacie oznaczony jako film na podstawie „Funny Games” (1997). Oba nakręcił Michael Haneke. Książki tu nie ma, więc kolekcja nazywa się „Wersje filmu: Funny Games” i zawiera także pierwowzór, oznaczony słowem **oryginał**.

## Kiedy powstaje kolekcja

- Potrzebne są **co najmniej dwa tytuły**, a choć jeden musi być w katalogu.
- Gdy wspólnym dziełem jest film albo serial, on sam też należy do kolekcji. Wystarczy więc jedna nowa wersja.
- Film na podstawie innego filmu należy także do książki, od której wszystko się zaczęło.
- Wersje filmu, które w całości mieszczą się w kolekcji książki, nie tworzą osobnej kolekcji.
- Film na podstawie dwóch książek jest w obu kolekcjach.
- Tytuł bez roku i bez numeru TMDB stoi na końcu i nie jest liczony.

**Czego portal nie robi:** kolekcja powstaje tylko z książki, opowiadania, sztuki, komiksu, filmu albo serialu. Nie ma kolekcji z mitologii, tekstów religijnych, prawdziwych wydarzeń, osób ani postaci, bo łączyłyby tytuły, które nie mają ze sobą nic wspólnego. Nie ma też kolekcji z fikcyjnych światów, gier, marek i franczyz ani kolekcji dłuższych niż 500 tytułów. Pomijane są pojedyncze odcinki i filmy dla dorosłych.

Portal nie pokazuje kolekcji, której wszystkie tytuły są już w jednej zwykłej serii. Wystarczy jeden dodatkowy tytuł i kolekcja zostaje. Moderator może ją przywrócić, zmieniając cokolwiek w **Popraw kolekcję**.

Gdy numery w Wikidacie prowadzą do dwóch różnych tytułów z katalogu, któryś jest błędny. Portal pomija taki wpis, a moderator widzi go z dopiskiem **Błędne numery w Wikidacie**.

## Brakujące tytuły portal dodaje sam

Gdy choć jeden tytuł z kolekcji jest na serwerze, ktoś o niego poprosił albo czeka on na premierę, pozostałe z numerem TMDB trafiają do katalogu z plakatem, opisem i ocenami. Część zwykłej serii pokazuje swoją kolekcję, ale nowych tytułów nie dodaje. Portal dodaje do 100 takich tytułów na godzinę. Nie ma ich w nowościach, powiadomieniach ani kalendarzu premier, a same nie otwierają następnych kolekcji.

Tytuł znika, gdy nic go już nie potrzebuje: z katalogu odszedł ostatni tytuł, od którego zaczęła się kolekcja, moderator ukrył kolekcję albo usunął z niej tytuł, albo wyłączono Wikidatę. Dzieje się to w ciągu godziny. Zostają tytuły, które ktoś ocenił, śledzi lub ma na liście.

## Co można zrobić

- **Obejrzeć całość:** w **Kolekcjach**, w zakładce **Ekranizacje i remaki**, albo na stronie tytułu, w wierszu **Ekranizacje i remaki**.
- **Wyszukać:** „adaptacje Dickensa” albo „na podstawie Opowieści wigilijnej”. Działa autor i tytuł, także odmienione.
- **Poprosić o brakujący tytuł albo go śledzić.** Śledzić można tytuły z numerem TMDB.

## Co może moderator

Na stronie kolekcji, w części **Popraw kolekcję**:

- zmienić tytuł, autora i rodzaj albo ukryć całą kolekcję,
- dodać tytuł z katalogu, usunąć go z kolekcji i przywrócić,
- połączyć dwie kolekcje, gdy to samo dzieło jest w Wikidacie zapisane dwa razy, i je rozłączyć,
- wydzielić część tytułów do nowej kolekcji.

Kolekcję dzieła, którego nie ma w Wikidacie, dodaje się w zakładce **Ekranizacje i remaki**. Zmiany moderatora są ważniejsze niż dane z Wikidaty i zostają po każdym sprawdzeniu. Każda jest w **Historii zmian** i można ją tam cofnąć.

## Jak często portal pyta

Portal pyta w tle, najwyżej raz na 10 sekund. Jedno pytanie obejmuje do 100 tytułów albo do 10 dzieł. O to samo pyta ponownie po około 60 dniach. Gdy odpowiedź jest niepełna, portal jej nie zapisuje, dzieli pytanie na mniejsze i próbuje ponownie. Gdy Wikidata prosi o przerwę, portal czeka tyle, ile trzeba.

## Czego się spodziewać

- **Dane uzupełniają ochotnicy.** Przy znanych dziełach są bogate, przy mniej znanych powiązania często brakuje. Na przykład „Karate Kid” z 2010 roku nie był tam 28.12.2026 oznaczony jako nowa wersja filmu z 1984.
- **Trafiają się luźne przeróbki i parodie**, bo też są „na podstawie”.
- **Podpowiedzi „Co obejrzeć” nie zapełnią się jedną historią.** Dwie wersje tego samego nie stoją tam obok siebie.

## Prywatność

Źródło jest domyślnie wyłączone. Włącza je główny administrator w **Kluczach i połączeniach**. Portal wysyła do `query.wikidata.org` tylko numery filmów i seriali z katalogu oraz numery dzieł w Wikidacie. Przedstawia się jako „Filmodex-bot”, bez adresu i danych Twojego portalu. Nie wysyła danych o osobach, serwerach ani o tym, kto co ogląda.

Po wyłączeniu portal przestaje pytać. Kolekcje zostają, ale tytuły dodane tylko przez nie znikają z katalogu.
